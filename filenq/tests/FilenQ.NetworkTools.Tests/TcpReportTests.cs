// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using FilenQ.NetworkTools.Workbench;

namespace FilenQ.NetworkTools.Tests;

/// <summary>What the report of a TCP check says for every way that a check can end.</summary>
[TestClass]
public sealed class TcpReportTests
{
	private static readonly NetworkTarget Target = new("example.com", 22);

	private static TcpAttempt Attempt(IPAddress address, TcpAttemptOutcome outcome, double milliseconds = 10, string? detail = null)
		=> ReportSamples.Attempt(address, outcome, milliseconds, detail);

	[TestMethod]
	public void A_port_that_accepts_a_connection_is_good_and_says_how_long_it_took()
	{
		ToolReport report = ToolReports.Describe(ReportSamples.Tcp(Target, Attempt(ReportSamples.V4, TcpAttemptOutcome.Connected, 23)));

		Assert.AreEqual(NetworkTool.Tcp, report.Tool);
		Assert.AreEqual(ReportSeverity.Good, report.Severity);
		Assert.AreEqual("example.com:22 accepted a connection in 23 ms.", report.Headline);
		Assert.AreEqual(2, report.Sections.Count);
		Assert.AreEqual("Target", report.Sections[0].Title);
		Assert.AreEqual("Connections", report.Sections[1].Title);
		Assert.AreEqual(new ReportLine("192.0.2.10", "connected in 23 ms", ReportSeverity.Good), report.Sections[1].Lines.Single());
	}

	[TestMethod]
	public void The_target_section_says_what_was_checked_and_what_became_of_the_name()
	{
		ToolReport report = ToolReports.Describe(ReportSamples.Tcp(Target, Attempt(ReportSamples.V4, TcpAttemptOutcome.Connected)));
		ReportSection target = report.Section("Target");

		Assert.AreEqual(new ReportLine("Target", "example.com:22"), target.Lines[0]);
		Assert.AreEqual(new ReportLine("Name lookup", "1 address in 12 ms", ReportSeverity.Info), target.Lines[1]);
	}

	[TestMethod]
	public void An_address_that_was_given_needs_no_lookup_and_an_address_of_version_6_is_written_in_brackets()
	{
		NetworkTarget address = new("2001:db8::10", 22);
		TcpCheckResult result = new(address, NameResolution.NotNeeded, TimeSpan.Zero, [ReportSamples.V6], [Attempt(ReportSamples.V6, TcpAttemptOutcome.Connected)], new TcpBanner(TcpBannerOutcome.NotRequested, [], false, null));

		ToolReport report = ToolReports.Describe(result);

		Assert.AreEqual("[2001:db8::10]:22 accepted a connection in 10 ms.", report.Headline);
		Assert.AreEqual("not needed: the target is an address", report.Line("Name lookup").Text);
	}

	[TestMethod]
	public void Every_address_that_accepts_a_connection_makes_the_headline_say_so()
	{
		ToolReport report = ToolReports.Describe(ReportSamples.Tcp(Target, Attempt(ReportSamples.V4, TcpAttemptOutcome.Connected), Attempt(ReportSamples.V6, TcpAttemptOutcome.Connected)));

		Assert.AreEqual(ReportSeverity.Good, report.Severity);
		Assert.AreEqual("example.com:22 accepted a connection at all 2 addresses.", report.Headline);
	}

	[TestMethod]
	public void A_port_that_works_at_one_address_and_not_at_the_other_is_a_warning()
	{
		ToolReport report = ToolReports.Describe(ReportSamples.Tcp(Target, Attempt(ReportSamples.V6, TcpAttemptOutcome.Unreachable, 2, "NetworkUnreachable"), Attempt(ReportSamples.V4, TcpAttemptOutcome.Connected)));

		Assert.AreEqual(ReportSeverity.Warning, report.Severity);
		Assert.AreEqual("example.com:22 accepted a connection at 1 of 2 addresses.", report.Headline);
	}

	[TestMethod]
	public void A_port_that_nothing_listens_on_is_bad_and_says_the_two_things_that_it_may_be()
	{
		ToolReport report = ToolReports.Describe(ReportSamples.Tcp(Target, Attempt(ReportSamples.V4, TcpAttemptOutcome.Refused, 1)));

		Assert.AreEqual(ReportSeverity.Bad, report.Severity);
		Assert.AreEqual("example.com:22 cannot be reached: the connection was refused: nothing listens on the port, or a firewall rejects it.", report.Headline);
	}

	[TestMethod]
	public void A_port_that_does_not_answer_is_bad_and_names_a_firewall_or_a_host_that_is_down()
	{
		ToolReport report = ToolReports.Describe(ReportSamples.Tcp(Target, Attempt(ReportSamples.V4, TcpAttemptOutcome.TimedOut, 5000), Attempt(ReportSamples.V4Other, TcpAttemptOutcome.TimedOut, 5000)));

		Assert.AreEqual(ReportSeverity.Bad, report.Severity);
		Assert.AreEqual("example.com:22 cannot be reached: nothing answered: a firewall may drop the packets, or the host is down.", report.Headline);
	}

	[TestMethod]
	public void A_port_without_a_route_is_bad_and_says_that_no_route_leads_to_it()
	{
		ToolReport report = ToolReports.Describe(ReportSamples.Tcp(Target, Attempt(ReportSamples.V4, TcpAttemptOutcome.Unreachable, 2)));

		Assert.AreEqual("example.com:22 cannot be reached: there is no route to it from this computer.", report.Headline);
	}

	[TestMethod]
	public void Addresses_that_failed_in_different_ways_are_a_port_that_accepted_nothing()
	{
		ToolReport report = ToolReports.Describe(ReportSamples.Tcp(Target, Attempt(ReportSamples.V4, TcpAttemptOutcome.Refused), Attempt(ReportSamples.V6, TcpAttemptOutcome.TimedOut, 5000)));

		Assert.AreEqual(ReportSeverity.Bad, report.Severity);
		Assert.AreEqual("example.com:22 cannot be reached: no address accepted a connection.", report.Headline);
	}

	[TestMethod]
	public void An_address_that_was_not_tried_does_not_hide_the_one_that_failed()
	{
		ToolReport report = ToolReports.Describe(ReportSamples.Tcp(Target, Attempt(ReportSamples.V4, TcpAttemptOutcome.Refused), Attempt(ReportSamples.V6, TcpAttemptOutcome.NotTried, 0, "the time was used up")));

		Assert.AreEqual("example.com:22 cannot be reached: the connection was refused: nothing listens on the port, or a firewall rejects it.", report.Headline);
		Assert.AreEqual(ReportSeverity.Info, report.Section("Connections").Lines[1].Severity);
	}

	[TestMethod]
	public void When_the_time_ran_out_before_any_address_was_tried_the_headline_says_that()
	{
		ToolReport report = ToolReports.Describe(ReportSamples.Tcp(Target, Attempt(ReportSamples.V4, TcpAttemptOutcome.NotTried, 0, "the time was used up")));

		Assert.AreEqual("example.com:22 cannot be reached: the time for the check was used up before an address was tried.", report.Headline);
	}

	[TestMethod]
	public void A_name_with_no_attempts_cannot_be_reached_because_there_was_no_address()
	{
		ToolReport report = ToolReports.Describe(ReportSamples.Tcp(Target));

		Assert.AreEqual("example.com:22 cannot be reached: there was no address to try.", report.Headline);
		Assert.AreEqual(1, report.Sections.Count, "A check with no attempt has no section of connections.");
	}

	[TestMethod]
	[DataRow(NameResolution.NotFound, "the name does not exist")]
	[DataRow(NameResolution.NoAddresses, "the name exists but has no IPv4 or IPv6 address")]
	[DataRow(NameResolution.TemporaryFailure, "the resolver could not answer now; trying again later may work")]
	[DataRow(NameResolution.TimedOut, "the resolver did not answer in time")]
	[DataRow(NameResolution.Failed, "the lookup failed")]
	public void A_name_that_was_not_resolved_is_bad_and_says_why(NameResolution resolution, string why)
	{
		TcpCheckResult result = new(Target, resolution, ReportSamples.Ms(30), [], [], new TcpBanner(TcpBannerOutcome.NotRequested, [], false, null));

		ToolReport report = ToolReports.Describe(result);

		Assert.AreEqual(ReportSeverity.Bad, report.Severity);
		Assert.AreEqual($"example.com:22 cannot be reached: the name was not resolved ({why}).", report.Headline);
		Assert.AreEqual(new ReportLine("Name lookup", why, ReportSeverity.Bad), report.Line("Name lookup"));
		Assert.AreEqual(1, report.Sections.Count);
	}

	[TestMethod]
	public void A_banner_that_was_received_is_shown_line_by_line_with_the_address_it_came_from()
	{
		TcpCheckResult result = ReportSamples.Tcp(Target, Attempt(ReportSamples.V4, TcpAttemptOutcome.Connected)) with
		{
			Banner = new TcpBanner(TcpBannerOutcome.Received, ["SSH-2.0-OpenSSH_9.6", "second"], false, ReportSamples.V4),
		};

		ReportSection banner = ToolReports.Describe(result).Section("Banner");

		Assert.AreEqual(new ReportLine("Received", "2 lines from 192.0.2.10"), banner.Lines[0]);
		Assert.AreEqual(new ReportLine("Line 1", "SSH-2.0-OpenSSH_9.6"), banner.Lines[1]);
		Assert.AreEqual(new ReportLine("Line 2", "second"), banner.Lines[2]);
		Assert.AreEqual(3, banner.Lines.Count);
	}

	[TestMethod]
	public void A_banner_that_was_cut_says_that_more_was_sent()
	{
		TcpCheckResult result = ReportSamples.Tcp(Target, Attempt(ReportSamples.V4, TcpAttemptOutcome.Connected)) with
		{
			Banner = new TcpBanner(TcpBannerOutcome.Received, ["one line"], true, null),
		};

		ReportSection banner = ToolReports.Describe(result).Section("Banner");

		Assert.AreEqual(new ReportLine("Received", "1 line"), banner.Lines[0]);
		Assert.AreEqual(new ReportLine("More", "the server sent more; the rest was not read"), banner.Lines[2]);
	}

	[TestMethod]
	public void A_server_that_sent_nothing_may_be_waiting_for_the_client_to_speak()
	{
		TcpCheckResult result = ReportSamples.Tcp(Target, Attempt(ReportSamples.V4, TcpAttemptOutcome.Connected)) with
		{
			Banner = new TcpBanner(TcpBannerOutcome.NotSent, [], false, ReportSamples.V4),
		};

		ReportLine line = ToolReports.Describe(result).Section("Banner").Lines.Single();

		Assert.AreEqual("Received", line.Label);
		Assert.Contains("wait for the client to speak first", line.Text);
		Assert.AreEqual(ReportSeverity.Info, line.Severity);
	}

	[TestMethod]
	public void A_server_that_hung_up_without_a_word_is_a_warning_on_its_line_and_not_on_the_whole_report()
	{
		TcpCheckResult result = ReportSamples.Tcp(Target, Attempt(ReportSamples.V4, TcpAttemptOutcome.Connected)) with
		{
			Banner = new TcpBanner(TcpBannerOutcome.ClosedByServer, [], false, ReportSamples.V4),
		};

		ToolReport report = ToolReports.Describe(result);

		Assert.AreEqual(ReportSeverity.Warning, report.Section("Banner").Lines.Single().Severity);
		Assert.AreEqual(ReportSeverity.Good, report.Severity);
	}

	[TestMethod]
	public void No_banner_section_is_made_when_none_was_asked_for()
		=> Assert.IsFalse(ToolReports.Describe(ReportSamples.Tcp(Target, Attempt(ReportSamples.V4, TcpAttemptOutcome.Connected))).Sections.Any(static section => section.Title == "Banner"));

	[TestMethod]
	public void A_text_that_a_server_sent_is_shown_as_the_tool_made_it_and_nothing_is_added_to_it()
	{
		TcpCheckResult result = ReportSamples.Tcp(Target, Attempt(ReportSamples.V4, TcpAttemptOutcome.Connected)) with
		{
			Banner = new TcpBanner(TcpBannerOutcome.Received, ["220 mail.example.com ESMTP ready?[31m"], false, ReportSamples.V4),
		};

		Assert.AreEqual("220 mail.example.com ESMTP ready?[31m", ToolReports.Describe(result).Line("Line 1").Text);
	}

	[TestMethod]
	public void A_null_result_is_refused()
		=> Assert.ThrowsExactly<ArgumentNullException>(() => ToolReports.Describe((TcpCheckResult)null!));
}
