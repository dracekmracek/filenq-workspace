// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.NetworkTools.Dns;
using FilenQ.NetworkTools.Workbench;

namespace FilenQ.NetworkTools.Tests;

/// <summary>What the report of a DNS query says for every way that a query can end.</summary>
[TestClass]
public sealed class DnsReportTests
{
	private static DnsQueryResult Answered(DnsResponse response, DnsTransportKind transport = DnsTransportKind.Udp)
		=> ReportSamples.DnsResult(response: response, transport: transport);

	[TestMethod]
	public void An_answer_with_records_is_good_and_the_headline_counts_them_and_names_the_server_and_the_transport()
	{
		ToolReport report = ToolReports.Describe(Answered(ReportSamples.DnsAnswer(answers: [ReportSamples.A("example.com.", "192.0.2.1"), ReportSamples.A("example.com.", "192.0.2.2")])));

		Assert.AreEqual(NetworkTool.Dns, report.Tool);
		Assert.AreEqual(ReportSeverity.Good, report.Severity);
		Assert.AreEqual("example.com. A: 2 records from 192.0.2.53:53 over UDP in 25 ms.", report.Headline);
	}

	[TestMethod]
	public void One_record_is_not_written_in_the_plural_and_an_answer_over_tcp_says_so()
	{
		ToolReport report = ToolReports.Describe(Answered(ReportSamples.DnsAnswer(answers: [ReportSamples.A("example.com.", "192.0.2.1")]), DnsTransportKind.Tcp));

		Assert.AreEqual("example.com. A: 1 record from 192.0.2.53:53 over TCP in 25 ms.", report.Headline);
	}

	[TestMethod]
	public void A_name_that_exists_without_a_record_of_the_type_is_a_warning_and_says_what_that_means()
	{
		ToolReport report = ToolReports.Describe(Answered(ReportSamples.DnsAnswer()));

		Assert.AreEqual(ReportSeverity.Warning, report.Severity);
		Assert.AreEqual("example.com. A: the name exists but holds no record of that type (NOERROR with no answer), as 192.0.2.53:53 says over UDP.", report.Headline);
	}

	[TestMethod]
	public void A_name_that_does_not_exist_is_a_warning_and_the_report_says_that_the_server_said_so()
	{
		ToolReport report = ToolReports.Describe(Answered(ReportSamples.DnsAnswer(DnsResponseCode.NameError)));

		Assert.AreEqual(ReportSeverity.Warning, report.Severity);
		Assert.AreEqual("example.com. A: the name does not exist (NXDOMAIN), as 192.0.2.53:53 says over UDP.", report.Headline);
	}

	[TestMethod]
	public void A_server_that_failed_is_bad_and_the_two_usual_reasons_are_named()
	{
		ToolReport report = ToolReports.Describe(Answered(ReportSamples.DnsAnswer(DnsResponseCode.ServerFailure)));

		Assert.AreEqual(ReportSeverity.Bad, report.Severity);
		Assert.AreEqual("192.0.2.53:53 could not answer example.com. A (SERVFAIL): its own lookup failed, or the signatures of the zone did not verify.", report.Headline);
	}

	[TestMethod]
	public void A_server_that_refused_is_bad_and_the_report_says_who_may_not_ask()
	{
		ToolReport report = ToolReports.Describe(Answered(ReportSamples.DnsAnswer(DnsResponseCode.Refused)));

		Assert.AreEqual(ReportSeverity.Bad, report.Severity);
		Assert.AreEqual("192.0.2.53:53 refused to answer example.com. A (REFUSED): it may not serve this computer, or may not look names up for others.", report.Headline);
	}

	[TestMethod]
	[DataRow(DnsResponseCode.FormatError, "FORMERR")]
	[DataRow(DnsResponseCode.NotImplemented, "NOTIMP")]
	[DataRow(DnsResponseCode.NotAuthoritative, "NOTAUTH")]
	[DataRow(DnsResponseCode.BadVersion, "BADVERS")]
	[DataRow((DnsResponseCode)4000, "RCODE4000")]
	public void Any_other_response_code_is_bad_and_is_named_as_dig_names_it(DnsResponseCode code, string name)
	{
		ToolReport report = ToolReports.Describe(Answered(ReportSamples.DnsAnswer(code)));

		Assert.AreEqual(ReportSeverity.Bad, report.Severity);
		Assert.AreEqual($"192.0.2.53:53 answered example.com. A with {name}.", report.Headline);
		Assert.AreEqual(name, report.Section("Server").Line("Status").Text);
	}

	[TestMethod]
	public void A_question_has_its_own_section_with_the_name_and_the_type_and_a_reverse_lookup_has_the_reverse_name()
	{
		ToolReport forward = ToolReports.Describe(Answered(ReportSamples.DnsAnswer()));
		ToolReport reverse = ToolReports.Describe(ReportSamples.DnsResult(response: ReportSamples.DnsAnswer(), question: DnsQuestion.Reverse(ReportSamples.V4)));

		Assert.AreEqual(new ReportLine("Question", "example.com. A"), forward.Section("Question").Lines.Single());
		Assert.AreEqual(new ReportLine("Question", "10.2.0.192.in-addr.arpa. PTR"), reverse.Section("Question").Lines.Single());
	}

	[TestMethod]
	public void The_server_section_has_the_server_the_transport_the_time_the_status_the_flags_and_the_size()
	{
		ReportSection server = ToolReports.Describe(Answered(ReportSamples.DnsAnswer())).Section("Server");

		Assert.AreEqual(new ReportLine("Server", "192.0.2.53:53"), server.Lines[0]);
		Assert.AreEqual(new ReportLine("Transport", "UDP"), server.Lines[1]);
		Assert.AreEqual(new ReportLine("Time", "25 ms"), server.Lines[2]);
		Assert.AreEqual(new ReportLine("Status", "NOERROR", ReportSeverity.Good), server.Lines[3]);
		Assert.AreEqual(new ReportLine("Flags", "qr rd ra", ReportSeverity.Info), server.Lines[4]);
		Assert.AreEqual(new ReportLine("Size", "64 bytes", ReportSeverity.Info), server.Lines[5]);
		Assert.AreEqual(6, server.Lines.Count);
	}

	[TestMethod]
	public void A_status_that_is_not_NOERROR_is_a_warning_on_its_line()
		=> Assert.AreEqual(ReportSeverity.Warning, ToolReports.Describe(Answered(ReportSamples.DnsAnswer(DnsResponseCode.NameError))).Section("Server").Line("Status").Severity);

	[TestMethod]
	public void Every_flag_of_the_header_that_is_set_is_written_as_dig_writes_it_and_none_is_none()
	{
		DnsHeaderBits all = DnsHeaderBits.Response | DnsHeaderBits.Authoritative | DnsHeaderBits.Truncated | DnsHeaderBits.RecursionDesired | DnsHeaderBits.RecursionAvailable | DnsHeaderBits.AuthenticData | DnsHeaderBits.CheckingDisabled;

		ReportLine everything = ToolReports.Describe(Answered(ReportSamples.DnsAnswer(flags: all))).Section("Server").Line("Flags");
		ReportLine nothing = ToolReports.Describe(Answered(ReportSamples.DnsAnswer(flags: DnsHeaderBits.None))).Section("Server").Line("Flags");

		Assert.AreEqual("qr aa tc rd ra ad cd", everything.Text);
		Assert.AreEqual(ReportSeverity.Warning, everything.Severity, "A cut answer is a warning.");
		Assert.AreEqual("none", nothing.Text);
		Assert.AreEqual(ReportSeverity.Info, nothing.Severity);
	}

	[TestMethod]
	public void An_answer_with_an_EDNS_record_says_its_version_its_payload_size_and_whether_signatures_were_asked_for()
	{
		DnsEdns plain = new(1232, 0, false, []);
		DnsEdns secure = new(4096, 0, true, [10]);

		string without = ToolReports.Describe(Answered(ReportSamples.DnsAnswer(edns: plain))).Section("Server").Line("EDNS").Text;
		string with = ToolReports.Describe(Answered(ReportSamples.DnsAnswer(edns: secure))).Section("Server").Line("EDNS").Text;

		Assert.AreEqual("version 0, payload size 1232", without);
		Assert.AreEqual("version 0, payload size 4096, DNSSEC records requested", with);
	}

	[TestMethod]
	public void An_answer_without_an_EDNS_record_has_no_such_line()
		=> Assert.IsFalse(ToolReports.Describe(Answered(ReportSamples.DnsAnswer())).Section("Server").Lines.Any(static line => line.Label == "EDNS"));

	[TestMethod]
	public void A_server_that_says_it_checked_the_signatures_is_quoted_and_not_believed()
	{
		DnsHeaderBits flags = DnsHeaderBits.Response | DnsHeaderBits.RecursionDesired | DnsHeaderBits.RecursionAvailable | DnsHeaderBits.AuthenticData;

		ReportLine line = ToolReports.Describe(Answered(ReportSamples.DnsAnswer(flags: flags))).Section("Server").Line("Signatures");

		Assert.Contains("this tool does not check them and takes nobody's word for it", line.Text);
		Assert.AreEqual(ReportSeverity.Info, line.Severity, "The server's word is no good news.");
	}

	[TestMethod]
	public void Each_section_of_records_has_its_count_in_its_title_and_a_line_of_a_zone_file_for_each_record()
	{
		DnsResponse response = ReportSamples.DnsAnswer(
			answers: [ReportSamples.A("example.com.", "192.0.2.1", 300), ReportSamples.A("example.com.", "192.0.2.2", 60)],
			authority: [ReportSamples.A("ns.example.com.", "192.0.2.53", 86400)],
			additional: [ReportSamples.A("extra.example.com.", "192.0.2.99", 5)]);

		ToolReport report = ToolReports.Describe(Answered(response));

		CollectionAssert.AreEqual(
			new[] { "Question", "Server", "Answer (2)", "Authority (1)", "Additional (1)", "Exchanges" },
			report.Sections.Select(static section => section.Title).ToArray());
		Assert.AreEqual(new ReportLine(string.Empty, "example.com.\t300\tIN\tA\t192.0.2.1"), report.Section("Answer (2)").Lines[0]);
		Assert.AreEqual(new ReportLine(string.Empty, "example.com.\t60\tIN\tA\t192.0.2.2"), report.Section("Answer (2)").Lines[1]);
		Assert.AreEqual("ns.example.com.\t86400\tIN\tA\t192.0.2.53", report.Section("Authority (1)").Lines.Single().Text);
	}

	[TestMethod]
	public void A_section_without_records_is_left_out()
	{
		ToolReport report = ToolReports.Describe(Answered(ReportSamples.DnsAnswer(answers: [ReportSamples.A("example.com.", "192.0.2.1")])));

		CollectionAssert.AreEqual(new[] { "Question", "Server", "Answer (1)", "Exchanges" }, report.Sections.Select(static section => section.Title).ToArray());
	}

	[TestMethod]
	public void A_record_is_in_the_copy_as_it_is_on_the_screen()
	{
		ToolReport report = ToolReports.Describe(Answered(ReportSamples.DnsAnswer(answers: [ReportSamples.A("example.com.", "192.0.2.1")])));

		Assert.Contains("  example.com.\t300\tIN\tA\t192.0.2.1", report.ToText());
		Assert.Contains("  example.com.\t300\tIN\tA\t192.0.2.1", report.ToCopyText());
	}

	[TestMethod]
	public void An_answer_that_was_cut_short_is_a_warning_with_the_way_to_get_all_of_it()
	{
		DnsResponse cut = ReportSamples.DnsAnswer(flags: DnsHeaderBits.Response | DnsHeaderBits.Truncated);
		DnsQueryResult result = ReportSamples.DnsResult(DnsOutcome.Truncated, cut);

		ToolReport report = ToolReports.Describe(result);

		Assert.AreEqual(ReportSeverity.Warning, report.Severity);
		Assert.AreEqual("example.com. A: the answer did not fit in a UDP datagram and was cut short; asking over TCP gives all of it.", report.Headline);
		Assert.AreEqual("qr tc", report.Section("Server").Line("Flags").Text);
	}

	[TestMethod]
	[DataRow(DnsOutcome.TimedOut, "example.com. A: no server answered in time.")]
	[DataRow(DnsOutcome.Unreachable, "example.com. A: no server could be reached; the network is down, there is no route, or nothing listens on the port of the server.")]
	[DataRow(DnsOutcome.Malformed, "example.com. A: a server answered with a message that cannot be read, or that does not answer the question.")]
	[DataRow(DnsOutcome.NoServers, "example.com. A: no server was given and this computer has none.")]
	[DataRow(DnsOutcome.Failed, "example.com. A: the query failed.")]
	public void A_query_that_got_no_answer_is_bad_and_has_only_the_question_and_the_exchanges(DnsOutcome outcome, string headline)
	{
		ToolReport report = ToolReports.Describe(ReportSamples.DnsResult(outcome, response: null, attempts: [ReportSamples.Exchange(outcome: DnsAttemptOutcome.TimedOut, milliseconds: 2000)]));

		Assert.AreEqual(ReportSeverity.Bad, report.Severity);
		Assert.AreEqual(headline, report.Headline);
		CollectionAssert.AreEqual(new[] { "Question", "Exchanges" }, report.Sections.Select(static section => section.Title).ToArray());
	}

	[TestMethod]
	public void A_query_without_exchanges_has_no_section_of_them()
	{
		ToolReport report = ToolReports.Describe(ReportSamples.DnsResult(DnsOutcome.NoServers, response: null, attempts: []));

		CollectionAssert.AreEqual(new[] { "Question" }, report.Sections.Select(static section => section.Title).ToArray());
	}

	[TestMethod]
	public void An_exchange_says_how_it_ended_in_the_words_of_its_outcome()
	{
		ReportSection exchanges = ToolReports.Describe(ReportSamples.DnsResult(
			DnsOutcome.Failed,
			response: null,
			attempts:
			[
				ReportSamples.Exchange("192.0.2.53:53", DnsTransportKind.Udp, DnsAttemptOutcome.Answered, 23),
				ReportSamples.Exchange("192.0.2.54:53", DnsTransportKind.Udp, DnsAttemptOutcome.TimedOut, 2000),
				ReportSamples.Exchange("192.0.2.55:53", DnsTransportKind.Tcp, DnsAttemptOutcome.Unreachable, 4, "ConnectionRefused"),
				ReportSamples.Exchange("[2001:db8::53]:53", DnsTransportKind.Tcp, DnsAttemptOutcome.Malformed, 9, "the ID is wrong"),
				ReportSamples.Exchange("192.0.2.56:53", DnsTransportKind.Udp, DnsAttemptOutcome.Failed, 1, "SocketError"),
			])).Section("Exchanges");

		Assert.AreEqual(new ReportLine("192.0.2.53:53", "UDP with EDNS: answered in 23 ms", ReportSeverity.Good), exchanges.Lines[0]);
		Assert.AreEqual(new ReportLine("192.0.2.54:53", "UDP with EDNS: no answer after 2.0 s", ReportSeverity.Bad), exchanges.Lines[1]);
		Assert.AreEqual(new ReportLine("192.0.2.55:53", "TCP with EDNS: unreachable after 4 ms (ConnectionRefused)", ReportSeverity.Bad), exchanges.Lines[2]);
		Assert.AreEqual(new ReportLine("[2001:db8::53]:53", "TCP with EDNS: a message that cannot be used came after 9 ms (the ID is wrong)", ReportSeverity.Bad), exchanges.Lines[3]);
		Assert.AreEqual(new ReportLine("192.0.2.56:53", "UDP with EDNS: failed after 1 ms (SocketError)", ReportSeverity.Bad), exchanges.Lines[4]);
	}

	[TestMethod]
	public void An_exchange_without_EDNS_does_not_say_so()
	{
		DnsAttempt plain = new(System.Net.IPEndPoint.Parse("192.0.2.53:53"), DnsTransportKind.Udp, false, DnsAttemptOutcome.Answered, ReportSamples.Ms(5), 0, null);

		ToolReport report = ToolReports.Describe(ReportSamples.DnsResult(response: ReportSamples.DnsAnswer(), attempts: [plain]));

		Assert.AreEqual("UDP: answered in 5 ms", report.Section("Exchanges").Lines.Single().Text);
	}

	[TestMethod]
	[DataRow(1, "; 1 datagram that did not answer the question was thrown away")]
	[DataRow(3, "; 3 datagrams that did not answer the question were thrown away")]
	public void Datagrams_that_did_not_answer_the_question_are_counted_so_that_a_forger_is_noticed(int ignored, string clause)
	{
		ToolReport report = ToolReports.Describe(ReportSamples.DnsResult(response: ReportSamples.DnsAnswer(), attempts: [ReportSamples.Exchange(ignored: ignored)]));

		Assert.AreEqual("UDP with EDNS: answered in 23 ms" + clause, report.Section("Exchanges").Lines.Single().Text);
	}

	[TestMethod]
	public void A_query_that_went_on_over_tcp_has_an_exchange_for_each_step_in_order()
	{
		DnsResponse full = ReportSamples.DnsAnswer(answers: [ReportSamples.A("example.com.", "192.0.2.1")]);

		ToolReport report = ToolReports.Describe(ReportSamples.DnsResult(
			response: full,
			transport: DnsTransportKind.Tcp,
			attempts:
			[
				ReportSamples.Exchange(transport: DnsTransportKind.Udp, milliseconds: 10),
				ReportSamples.Exchange(transport: DnsTransportKind.Tcp, milliseconds: 15),
			]));

		CollectionAssert.AreEqual(
			new[] { "UDP with EDNS: answered in 10 ms", "TCP with EDNS: answered in 15 ms" },
			report.Section("Exchanges").Lines.Select(static line => line.Text).ToArray());
	}

	[TestMethod]
	public void A_name_that_the_record_wrote_with_an_escape_stays_as_it_was_written()
	{
		DnsRecord record = ReportSamples.A("a\\010b.example.com.", "192.0.2.1");

		ToolReport report = ToolReports.Describe(Answered(ReportSamples.DnsAnswer(answers: [record])));

		Assert.AreEqual("a\\010b.example.com.\t300\tIN\tA\t192.0.2.1", report.Section("Answer (1)").Lines.Single().Text);
	}

	[TestMethod]
	public void A_null_result_is_refused()
		=> Assert.ThrowsExactly<ArgumentNullException>(() => ToolReports.Describe((DnsQueryResult)null!));
}
