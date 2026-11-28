// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.NetworkTools.Tls;
using FilenQ.NetworkTools.Workbench;

namespace FilenQ.NetworkTools.Tests;

/// <summary>What the report of a TLS inspection says for every way that an inspection can end.</summary>
[TestClass]
public sealed class TlsReportTests
{
	[TestMethod]
	public void A_certificate_that_FilenQ_accepts_is_good_and_the_headline_says_how_long_it_has()
	{
		ToolReport report = ToolReports.Describe(ReportSamples.Inspection());

		Assert.AreEqual(NetworkTool.Tls, report.Tool);
		Assert.AreEqual(ReportSeverity.Good, report.Severity);
		Assert.AreEqual("example.com:443 is accepted over TLS 1.3; the certificate has 200 days left.", report.Headline);
	}

	[TestMethod]
	public void The_sections_of_an_inspection_that_completed_are_the_target_the_connection_the_verdict_and_the_certificate()
	{
		ToolReport report = ToolReports.Describe(ReportSamples.Inspection());

		CollectionAssert.AreEqual(new[] { "Target", "Connection", "Verdict", "Certificate of the server" }, report.Sections.Select(static section => section.Title).ToArray());
	}

	[TestMethod]
	public void The_connection_section_has_the_address_the_times_the_protocol_the_cipher_and_the_application_protocol()
	{
		ReportSection connection = ToolReports.Describe(ReportSamples.Inspection()).Section("Connection");

		Assert.AreEqual(new ReportLine("Address", "192.0.2.10"), connection.Lines[0]);
		Assert.AreEqual(new ReportLine("Connect", "20 ms"), connection.Lines[1]);
		Assert.AreEqual(new ReportLine("Handshake", "45 ms"), connection.Lines[2]);
		Assert.AreEqual(new ReportLine("Protocol", "TLS 1.3"), connection.Lines[3]);
		Assert.AreEqual(new ReportLine("Cipher suite", "TLS_AES_256_GCM_SHA384"), connection.Lines[4]);
		Assert.AreEqual(new ReportLine("Application protocol", "h2"), connection.Lines[5]);
	}

	[TestMethod]
	public void A_version_of_TLS_and_a_missing_cipher_and_protocol_are_said_in_words()
	{
		TlsInspection inspection = ReportSamples.Inspection(protocol: TlsProtocolVersion.Tls12) with { CipherSuite = null, ApplicationProtocol = null };

		ReportSection connection = ToolReports.Describe(inspection).Section("Connection");

		Assert.AreEqual("TLS 1.2", connection.Lines.First(static line => line.Label == "Protocol").Text);
		Assert.AreEqual("not reported", connection.Lines.First(static line => line.Label == "Cipher suite").Text);
		Assert.AreEqual("none chosen", connection.Lines.First(static line => line.Label == "Application protocol").Text);
	}

	[TestMethod]
	public void A_certificate_that_expires_within_thirty_days_is_a_warning_even_though_it_is_accepted()
	{
		TlsInspection inspection = ReportSamples.Inspection(chain: [ReportSamples.Certificate(validFor: TimeSpan.FromDays(10))]);

		ToolReport report = ToolReports.Describe(inspection);

		Assert.AreEqual(ReportSeverity.Warning, report.Severity);
		Assert.AreEqual("example.com:443 is accepted over TLS 1.3, but its certificate expires soon (10 days left).", report.Headline);
		Assert.AreEqual(ReportSeverity.Warning, report.Line("Valid").Severity);
		Assert.Contains("it expires soon", report.Line("Valid").Text);
	}

	[TestMethod]
	public void A_certificate_with_thirty_days_left_is_not_yet_a_warning()
	{
		TlsInspection inspection = ReportSamples.Inspection(chain: [ReportSamples.Certificate(validFor: TimeSpan.FromDays(30))]);

		Assert.AreEqual(ReportSeverity.Good, ToolReports.Describe(inspection).Severity);
	}

	[TestMethod]
	public void A_certificate_that_FilenQ_does_not_accept_is_bad_and_each_defect_is_a_line()
	{
		TlsInspection inspection = ReportSamples.Inspection(accepted: false, problems: TlsCertificateProblems.UnknownAuthority | TlsCertificateProblems.NameMismatch);

		ToolReport report = ToolReports.Describe(inspection);
		ReportSection verdict = report.Section("Verdict");

		Assert.AreEqual(ReportSeverity.Bad, report.Severity);
		Assert.StartsWith("example.com:443: FilenQ would not accept this certificate: ", report.Headline);
		Assert.Contains("does not lead to an authority", report.Headline);
		Assert.Contains("does not list the name example.com", report.Headline);
		Assert.AreEqual(new ReportLine("FilenQ's rules", "the certificate is not accepted", ReportSeverity.Bad), verdict.Lines[0]);
		Assert.AreEqual(3, verdict.Lines.Count);
		Assert.IsTrue(verdict.Lines.Skip(1).All(static line => line.Label == "Problem" && line.Severity is ReportSeverity.Bad));
	}

	[TestMethod]
	public void An_accepted_certificate_has_a_verdict_line_and_no_problem()
	{
		ReportSection verdict = ToolReports.Describe(ReportSamples.Inspection()).Section("Verdict");

		Assert.AreEqual(new ReportLine("FilenQ's rules", "the certificate is accepted", ReportSeverity.Good), verdict.Lines.Single());
	}

	[TestMethod]
	[DataRow(TlsCertificateProblems.NotPresented, "the server presented no certificate")]
	[DataRow(TlsCertificateProblems.UnknownAuthority, "self-signed, or signed by an authority that is not known here")]
	[DataRow(TlsCertificateProblems.NameMismatch, "only the names it lists count, not its common name")]
	[DataRow(TlsCertificateProblems.Untrustworthy, "a signature that does not verify")]
	[DataRow(TlsCertificateProblems.NotPinned, "only a pinned certificate is accepted")]
	public void Every_defect_has_its_own_sentence(TlsCertificateProblems problem, string fragment)
	{
		List<ReportLine> lines = ToolReports.ProblemLines(problem, "example.com", ReportSamples.Certificate(), ReportSamples.Now);

		Assert.AreEqual(1, lines.Count);
		Assert.AreEqual("Problem", lines[0].Label);
		Assert.Contains(fragment, lines[0].Text);
		Assert.AreEqual(ReportSeverity.Bad, lines[0].Severity);
	}

	[TestMethod]
	public void A_certificate_that_has_expired_says_when_and_one_that_is_not_valid_yet_says_when_it_will_be()
	{
		TlsCertificateInfo expired = ReportSamples.Certificate(validFrom: TimeSpan.FromDays(-400), validFor: TimeSpan.FromDays(-35));
		TlsCertificateInfo future = ReportSamples.Certificate(validFrom: TimeSpan.FromDays(5), validFor: TimeSpan.FromDays(300));

		string expiredText = ToolReports.ProblemLines(TlsCertificateProblems.OutsideValidity, "example.com", expired, ReportSamples.Now).Single().Text;
		string futureText = ToolReports.ProblemLines(TlsCertificateProblems.OutsideValidity, "example.com", future, ReportSamples.Now).Single().Text;
		string unknownText = ToolReports.ProblemLines(TlsCertificateProblems.OutsideValidity, "example.com", null, ReportSamples.Now).Single().Text;

		Assert.AreEqual("the certificate expired on 2026-10-24 12:00:00 UTC", expiredText);
		Assert.AreEqual("the certificate is not valid until 2026-12-03 12:00:00 UTC", futureText);
		Assert.AreEqual("the certificate has expired or is not valid yet", unknownText);
	}

	[TestMethod]
	public void A_name_that_is_not_listed_is_named_in_the_sentence()
		=> Assert.Contains("does not list the name db.internal", ToolReports.ProblemLines(TlsCertificateProblems.NameMismatch, "db.internal", null, ReportSamples.Now).Single().Text);

	[TestMethod]
	public void A_server_that_presented_no_certificate_is_said_so_in_the_headline_and_has_no_certificate_section()
	{
		TlsInspection inspection = ReportSamples.Inspection(accepted: false, problems: TlsCertificateProblems.NotPresented, chain: []);

		ToolReport report = ToolReports.Describe(inspection);

		Assert.AreEqual("example.com:443: FilenQ would not accept this certificate: the server presented no certificate.", report.Headline);
		Assert.IsFalse(report.Sections.Any(static section => section.Title.StartsWith("Certificate", StringComparison.Ordinal)));
	}

	[TestMethod]
	public void A_chain_has_a_section_for_the_server_and_one_for_each_certificate_above_it()
	{
		TlsInspection inspection = ReportSamples.Inspection(chain:
		[
			ReportSamples.Certificate(),
			ReportSamples.Certificate("CN=Example CA", "CN=Root", authority: true),
			ReportSamples.Certificate("CN=Root", "CN=Root", authority: true, selfIssued: true),
		]);

		ToolReport report = ToolReports.Describe(inspection);

		CollectionAssert.AreEqual(
			new[] { "Target", "Connection", "Verdict", "Certificate of the server", "Chain, certificate 2", "Chain, certificate 3" },
			report.Sections.Select(static section => section.Title).ToArray());
		Assert.AreEqual("CN=Example CA", report.Section("Chain, certificate 2").Lines[0].Text);
		Assert.AreEqual("certificate authority", report.Section("Chain, certificate 2").Line("Role").Text);
		Assert.AreEqual("certificate authority, self-issued", report.Section("Chain, certificate 3").Line("Role").Text);
	}

	[TestMethod]
	public void The_certificate_of_the_server_has_every_fact_that_a_person_needs_to_pin_it()
	{
		ReportSection certificate = ToolReports.Describe(ReportSamples.Inspection()).Section("Certificate of the server");

		Assert.AreEqual(new ReportLine("Subject", "CN=example.com"), certificate.Lines[0]);
		Assert.AreEqual(new ReportLine("Issuer", "CN=Example CA"), certificate.Lines[1]);
		Assert.AreEqual("2026-08-20 12:00:00 UTC to 2027-06-16 12:00:00 UTC (200 days left)", certificate.Line("Valid").Text);
		Assert.AreEqual("example.com, www.example.com", certificate.Line("Names").Text);
		Assert.AreEqual("RSA 2048 bits", certificate.Line("Key").Text);
		Assert.AreEqual("sha256WithRSAEncryption", certificate.Line("Signature").Text);
		Assert.AreEqual("0A1B2C", certificate.Line("Serial number").Text);
		Assert.AreEqual("SHA256:" + new string('A', 43), certificate.Line("Fingerprint (pin)").Text);
		Assert.AreEqual("AA:BB:CC", certificate.Line("Fingerprint (hex)").Text);
		Assert.AreEqual("digitalSignature, keyEncipherment", certificate.Line("Key usage").Text);
		Assert.AreEqual("serverAuth", certificate.Line("Extended key usage").Text);
		Assert.AreEqual("not an authority", certificate.Line("Role").Text);
	}

	[TestMethod]
	public void The_validity_of_a_certificate_that_is_expired_or_not_yet_valid_is_bad()
	{
		ReportLine expired = ToolReports.CertificateLines(ReportSamples.Certificate(validFrom: TimeSpan.FromDays(-400), validFor: TimeSpan.FromDays(-35)), ReportSamples.Now, checkExpiry: true).First(static line => line.Label == "Valid");
		ReportLine future = ToolReports.CertificateLines(ReportSamples.Certificate(validFrom: TimeSpan.FromDays(5), validFor: TimeSpan.FromDays(300)), ReportSamples.Now, checkExpiry: true).First(static line => line.Label == "Valid");

		Assert.AreEqual(ReportSeverity.Bad, expired.Severity);
		Assert.Contains("expired 35 days ago", expired.Text);
		Assert.AreEqual(ReportSeverity.Bad, future.Severity);
		Assert.Contains("not valid yet", future.Text);
	}

	[TestMethod]
	public void An_issuer_that_expires_soon_is_not_a_warning_because_only_the_certificate_of_the_server_is_checked_for_that()
	{
		ReportLine line = ToolReports.IssuerLines(ReportSamples.Certificate(validFor: TimeSpan.FromDays(3)), ReportSamples.Now).First(static candidate => candidate.Label == "Valid");

		Assert.AreEqual(ReportSeverity.Info, line.Severity);
	}

	[TestMethod]
	public void Only_the_first_names_of_a_certificate_are_listed_and_the_rest_is_counted()
	{
		string[] names = [.. Enumerable.Range(1, 15).Select(static i => $"h{i}.example.com")];
		TlsInspection inspection = ReportSamples.Inspection(chain: [ReportSamples.Certificate(names: names, nameCount: 100)]);

		string text = ToolReports.Describe(inspection).Line("Names").Text;

		Assert.StartsWith("h1.example.com, h2.example.com", text);
		Assert.Contains("h12.example.com", text);
		Assert.DoesNotContain("h13.example.com", text);
		Assert.EndsWith(" and 88 more", text);
	}

	[TestMethod]
	public void A_certificate_that_lists_no_name_is_a_warning_on_its_line()
	{
		ReportLine line = ToolReports.Describe(ReportSamples.Inspection(chain: [ReportSamples.Certificate(names: [], nameCount: 0)])).Line("Names");

		Assert.AreEqual(new ReportLine("Names", "the certificate lists none", ReportSeverity.Warning), line);
	}

	[TestMethod]
	[DataRow("RSA", 3072, null, "RSA 3072 bits")]
	[DataRow("ECDSA", 256, "P-256", "ECDSA P-256 256 bits")]
	[DataRow("Ed25519", null, null, "Ed25519")]
	[DataRow("1.2.3.4", null, null, "1.2.3.4")]
	public void The_key_is_written_with_its_algorithm_its_curve_and_its_size_when_it_has_them(string algorithm, int? bits, string? curve, string expected)
	{
		ReportSection certificate = ToolReports.Describe(ReportSamples.Inspection(chain: [ReportSamples.Certificate(keyAlgorithm: algorithm, keyBits: bits, curve: curve)])).Section("Certificate of the server");

		Assert.AreEqual(expected, certificate.Line("Key").Text);
	}

	[TestMethod]
	public void A_name_that_was_not_resolved_ends_the_report_with_the_lookup_and_nothing_else()
	{
		TlsInspection inspection = ReportSamples.Inspection(TlsInspectionOutcome.ResolveFailed, resolution: NameResolution.NotFound, attempts: []);

		ToolReport report = ToolReports.Describe(inspection);

		Assert.AreEqual(ReportSeverity.Bad, report.Severity);
		Assert.AreEqual("example.com:443 cannot be reached: the name was not resolved (the name does not exist).", report.Headline);
		CollectionAssert.AreEqual(new[] { "Target" }, report.Sections.Select(static section => section.Title).ToArray());
		Assert.AreEqual(new ReportLine("Name lookup", "the name does not exist", ReportSeverity.Bad), report.Line("Name lookup"));
	}

	[TestMethod]
	public void A_server_that_could_not_be_connected_to_has_a_section_of_its_attempts()
	{
		TlsInspection inspection = ReportSamples.Inspection(TlsInspectionOutcome.ConnectFailed, attempts: [ReportSamples.Attempt(ReportSamples.V4, TcpAttemptOutcome.Refused, 1)]);

		ToolReport report = ToolReports.Describe(inspection);

		Assert.AreEqual("example.com:443 cannot be reached: the connection was refused: nothing listens on the port, or a firewall rejects it.", report.Headline);
		CollectionAssert.AreEqual(new[] { "Target", "Connections" }, report.Sections.Select(static section => section.Title).ToArray());
		Assert.AreEqual(ReportSeverity.Bad, report.Section("Connections").Lines.Single().Severity);
	}

	[TestMethod]
	public void A_handshake_that_failed_says_what_the_system_said()
	{
		TlsInspection inspection = ReportSamples.Inspection(TlsInspectionOutcome.HandshakeFailed, accepted: false, failureDetail: "the server does not speak TLS");

		ToolReport report = ToolReports.Describe(inspection);

		Assert.AreEqual(ReportSeverity.Bad, report.Severity);
		Assert.AreEqual("The TLS handshake with example.com:443 failed: the server does not speak TLS.", report.Headline);
		Assert.AreEqual(new ReportLine("Failure", "the server does not speak TLS", ReportSeverity.Bad), report.Section("Connection").Line("Failure"));
		Assert.IsFalse(report.Sections.Any(static section => section.Title == "Verdict"));
	}

	[TestMethod]
	public void A_handshake_that_failed_without_a_reason_lists_what_it_may_have_been()
	{
		ToolReport report = ToolReports.Describe(ReportSamples.Inspection(TlsInspectionOutcome.HandshakeFailed, accepted: false));

		Assert.Contains("does not speak TLS, offers no version or cipher that was offered to it, or hung up", report.Headline);
	}

	[TestMethod]
	public void A_handshake_that_took_too_long_is_bad_and_has_the_connection_section()
	{
		ToolReport report = ToolReports.Describe(ReportSamples.Inspection(TlsInspectionOutcome.TimedOut, accepted: false));

		Assert.AreEqual(ReportSeverity.Bad, report.Severity);
		Assert.AreEqual("The TLS handshake with example.com:443 did not complete in the time that was given.", report.Headline);
		Assert.IsTrue(report.Sections.Any(static section => section.Title == "Connection"));
	}

	[TestMethod]
	public void An_inspection_of_an_address_that_has_a_server_name_shows_the_name_that_was_checked()
	{
		TlsInspection inspection = new(new NetworkTarget("192.0.2.10", 8443), "app.example.com", TlsInspectionOutcome.Completed)
		{
			Resolution = NameResolution.NotNeeded,
			Chain = [ReportSamples.Certificate()],
			Accepted = true,
			InspectedAt = ReportSamples.Now,
			Protocol = TlsProtocolVersion.Tls13,
		};

		ReportSection target = ToolReports.Describe(inspection).Section("Target");

		Assert.AreEqual(new ReportLine("Target", "192.0.2.10:8443"), target.Lines[0]);
		Assert.AreEqual(new ReportLine("Server name", "app.example.com"), target.Lines[1]);
		Assert.AreEqual(2, target.Lines.Count, "An address needs no lookup, and the report does not say so.");
	}

	[TestMethod]
	public void A_null_inspection_is_refused()
		=> Assert.ThrowsExactly<ArgumentNullException>(() => ToolReports.Describe((TlsInspection)null!));
}
