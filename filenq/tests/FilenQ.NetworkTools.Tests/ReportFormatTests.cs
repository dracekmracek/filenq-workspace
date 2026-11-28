// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using FilenQ.NetworkTools.Workbench;

namespace FilenQ.NetworkTools.Tests;

/// <summary>The words and numbers that every report uses.</summary>
[TestClass]
public sealed class ReportFormatTests
{
	[TestMethod]
	[DataRow(0.0, "<1 ms")]
	[DataRow(0.4, "<1 ms")]
	[DataRow(0.5, "1 ms")]
	[DataRow(1.0, "1 ms")]
	[DataRow(23.4, "23 ms")]
	[DataRow(23.5, "24 ms")]
	[DataRow(999.4, "999 ms")]
	[DataRow(999.6, "1.0 s")]
	[DataRow(1000.0, "1.0 s")]
	[DataRow(1549.0, "1.5 s")]
	[DataRow(1250.0, "1.3 s")]
	[DataRow(2250.0, "2.3 s")]
	[DataRow(1249.0, "1.2 s")]
	[DataRow(59949.0, "59.9 s")]
	[DataRow(59960.0, "1 min 00 s")]
	[DataRow(60000.0, "1 min 00 s")]
	[DataRow(125000.0, "2 min 05 s")]
	[DataRow(-5.0, "<1 ms")]
	public void A_duration_is_written_in_the_unit_that_a_person_reads(double milliseconds, string expected)
		=> Assert.AreEqual(expected, ReportFormat.Duration(TimeSpan.FromMilliseconds(milliseconds)));

	[TestMethod]
	[DataRow(1, "1 address")]
	[DataRow(0, "0 addresses")]
	[DataRow(2, "2 addresses")]
	[DataRow(11, "11 addresses")]
	public void A_count_has_its_noun_in_the_right_number(int count, string expected)
		=> Assert.AreEqual(expected, ReportFormat.Count(count, "address", "addresses"));

	[TestMethod]
	public void A_moment_is_written_in_utc_to_the_second_whatever_its_offset()
	{
		Assert.AreEqual("2026-11-28 12:00:00 UTC", ReportFormat.Moment(new DateTimeOffset(2026, 11, 28, 12, 0, 0, TimeSpan.Zero)));
		Assert.AreEqual("2026-11-28 12:00:00 UTC", ReportFormat.Moment(new DateTimeOffset(2026, 11, 28, 14, 0, 0, TimeSpan.FromHours(2))));
		Assert.AreEqual("2027-01-05 00:00:09 UTC", ReportFormat.Moment(new DateTimeOffset(2027, 1, 5, 0, 0, 9, TimeSpan.Zero)));
	}

	[TestMethod]
	[DataRow(12.5, "12 days left")]
	[DataRow(1.0, "1 day left")]
	[DataRow(0.99, "23 hours left")]
	[DataRow(0.05, "1 hour left")]
	[DataRow(0.02, "28 minutes left")]
	[DataRow(0.0, "0 minutes left")]
	[DataRow(-2.5, "2 days ago")]
	[DataRow(-1.0, "1 day ago")]
	[DataRow(-0.1, "2 hours ago")]
	public void What_a_certificate_has_left_is_written_in_its_largest_whole_unit(double days, string expected)
		=> Assert.AreEqual(expected, ReportFormat.Remaining(TimeSpan.FromDays(days)));

	[TestMethod]
	public void Exactly_an_hour_is_an_hour_and_not_sixty_minutes()
	{
		Assert.AreEqual("1 hour left", ReportFormat.Remaining(TimeSpan.FromHours(1)));
		Assert.AreEqual("59 minutes left", ReportFormat.Remaining(TimeSpan.FromMinutes(59.5)));
		Assert.AreEqual("1 hour ago", ReportFormat.Remaining(TimeSpan.FromHours(-1)));
	}

	[TestMethod]
	public void What_a_lookup_came_to_is_said_for_every_result()
	{
		Assert.AreEqual("not needed: the target is an address", ReportFormat.Resolution(NameResolution.NotNeeded, 0, null));
		Assert.AreEqual("2 addresses in 12 ms", ReportFormat.Resolution(NameResolution.Resolved, 2, TimeSpan.FromMilliseconds(12)));
		Assert.AreEqual("1 address", ReportFormat.Resolution(NameResolution.Resolved, 1, null));
		Assert.AreEqual("resolved", ReportFormat.Resolution(NameResolution.Resolved, -1, null));
		Assert.AreEqual("0 addresses", ReportFormat.Resolution(NameResolution.Resolved, 0, null));
		Assert.AreEqual("resolved in 5 ms", ReportFormat.Resolution(NameResolution.Resolved, -1, TimeSpan.FromMilliseconds(5)));
		Assert.AreEqual("the name does not exist", ReportFormat.Resolution(NameResolution.NotFound, 0, null));
		Assert.AreEqual("the name exists but has no IPv4 or IPv6 address", ReportFormat.Resolution(NameResolution.NoAddresses, 0, null));
		Assert.Contains("trying again later", ReportFormat.Resolution(NameResolution.TemporaryFailure, 0, null));
		Assert.AreEqual("the resolver did not answer in time", ReportFormat.Resolution(NameResolution.TimedOut, 0, null));
		Assert.AreEqual("the lookup failed", ReportFormat.Resolution(NameResolution.Failed, 0, null));
	}

	[TestMethod]
	public void Only_a_name_that_was_not_turned_into_an_address_is_a_failed_lookup()
	{
		Assert.IsFalse(ReportFormat.ResolutionFailed(NameResolution.NotNeeded));
		Assert.IsFalse(ReportFormat.ResolutionFailed(NameResolution.Resolved));

		foreach (NameResolution failed in new[] { NameResolution.NotFound, NameResolution.NoAddresses, NameResolution.TemporaryFailure, NameResolution.TimedOut, NameResolution.Failed })
			Assert.IsTrue(ReportFormat.ResolutionFailed(failed), failed.ToString());
	}

	[TestMethod]
	public void Every_end_of_a_connection_attempt_is_a_line_that_says_what_it_means()
	{
		IPAddress address = ReportSamples.V4;

		ReportLine connected = ReportFormat.Attempt(ReportSamples.Attempt(address, TcpAttemptOutcome.Connected, 23));
		ReportLine refused = ReportFormat.Attempt(ReportSamples.Attempt(address, TcpAttemptOutcome.Refused, 1));
		ReportLine timedOut = ReportFormat.Attempt(ReportSamples.Attempt(address, TcpAttemptOutcome.TimedOut, 5000));
		ReportLine unreachable = ReportFormat.Attempt(ReportSamples.Attempt(address, TcpAttemptOutcome.Unreachable, 2, "NetworkUnreachable"));
		ReportLine failed = ReportFormat.Attempt(ReportSamples.Attempt(address, TcpAttemptOutcome.Failed, 3, "ConnectionAborted"));
		ReportLine notTried = ReportFormat.Attempt(ReportSamples.Attempt(address, TcpAttemptOutcome.NotTried, 0, "the time was used up"));

		Assert.AreEqual(new ReportLine("192.0.2.10", "connected in 23 ms", ReportSeverity.Good), connected);
		Assert.AreEqual(ReportSeverity.Bad, refused.Severity);
		Assert.AreEqual(ReportSeverity.Bad, timedOut.Severity);
		Assert.AreEqual(ReportSeverity.Bad, unreachable.Severity);
		Assert.AreEqual("refused after 1 ms: nothing listens on the port, or a firewall rejects it", refused.Text);
		Assert.AreEqual("no answer after 5.0 s: a firewall may drop the packets", timedOut.Text);
		Assert.AreEqual("unreachable after 2 ms: there is no route to the address from this computer (NetworkUnreachable)", unreachable.Text);
		Assert.AreEqual("failed after 3 ms (ConnectionAborted)", failed.Text);
		Assert.AreEqual(ReportSeverity.Bad, failed.Severity);
		Assert.AreEqual(new ReportLine("192.0.2.10", "not tried (the time was used up)", ReportSeverity.Info), notTried);
	}

	[TestMethod]
	public void An_outcome_that_has_no_words_is_named_with_its_detail()
	{
		ReportLine odd = ReportFormat.Attempt(ReportSamples.Attempt(ReportSamples.V4, (TcpAttemptOutcome)99, 4, "odd"));

		Assert.AreEqual(new ReportLine("192.0.2.10", "99 (odd)", ReportSeverity.Info), odd);
	}

	[TestMethod]
	public void An_address_of_version_6_is_written_the_way_the_system_writes_it()
		=> Assert.AreEqual("2001:db8::10", ReportFormat.Address(ReportSamples.V6));

	[TestMethod]
	[DataRow("Authorization")]
	[DataRow("authorization")]
	[DataRow("Proxy-Authorization")]
	[DataRow("Cookie")]
	[DataRow("Set-Cookie")]
	[DataRow("SET-COOKIE")]
	[DataRow("Set-Cookie2")]
	[DataRow("Authentication-Info")]
	[DataRow("Proxy-Authentication-Info")]
	[DataRow("X-Api-Key")]
	[DataRow("X-Auth-Token")]
	[DataRow("X-CSRF-Token")]
	[DataRow("X-Amz-Security-Token")]
	[DataRow("X-Session-Id")]
	[DataRow("X-Client-Secret")]
	[DataRow("X-Password-Hint")]
	[DataRow("X-Credentials")]
	[DataRow("X-Signature")]
	[DataRow("X-Passwd")]
	public void A_header_whose_value_may_be_a_secret_is_known_by_its_name(string name)
		=> Assert.IsTrue(ReportFormat.IsSecretHeader(name), name);

	[TestMethod]
	[DataRow("Content-Type")]
	[DataRow("Content-Length")]
	[DataRow("Server")]
	[DataRow("Date")]
	[DataRow("Location")]
	[DataRow("Cache-Control")]
	[DataRow("ETag")]
	[DataRow("WWW-Authenticate")]
	[DataRow("Keep-Alive")]
	[DataRow("X-Request-Id")]
	public void A_header_that_names_nothing_secret_is_not_taken_for_one(string name)
		=> Assert.IsFalse(ReportFormat.IsSecretHeader(name), name);

	[TestMethod]
	[DataRow("https://example.com/next", "https://example.com/next")]
	[DataRow("/next?code=abc123", "/next?***")]
	[DataRow("https://example.com/a?b=1&c=2", "https://example.com/a?***")]
	[DataRow("/a?", "/a?***")]
	[DataRow("?code=abc123", "?***")]
	[DataRow("/a?x=1?y=2", "/a?***")]
	[DataRow("", "")]
	public void The_query_of_an_address_is_the_part_that_a_copy_does_not_keep(string value, string expected)
		=> Assert.AreEqual(expected, ReportFormat.WithoutQuery(value));

	[TestMethod]
	[DataRow("", "(none)")]
	[DataRow("one", "one")]
	[DataRow("one\n", "one")]
	[DataRow("one\ntwo", "one|two")]
	[DataRow("one\r\ntwo\r\n", "one|two")]
	[DataRow("one\rtwo", "one|two")]
	[DataRow("one\n\ntwo", "one||two")]
	[DataRow("\none", "|one")]
	public void The_lines_of_a_text_end_at_line_feeds_and_carriage_returns_and_the_last_break_makes_no_empty_line(string text, string expected)
	{
		string[] lines = [.. ReportFormat.Lines(text)];

		Assert.AreEqual(expected, lines.Length == 0 ? "(none)" : string.Join('|', lines));
	}
}
