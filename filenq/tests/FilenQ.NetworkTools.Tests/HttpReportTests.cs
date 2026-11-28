// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.NetworkTools.Http;
using FilenQ.NetworkTools.Tls;
using FilenQ.NetworkTools.Workbench;

namespace FilenQ.NetworkTools.Tests;

/// <summary>What the report of an HTTP probe says for every way that a probe can end, and what it keeps off the clipboard.</summary>
[TestClass]
public sealed class HttpReportTests
{
	private static ToolReport Describe(HttpProbeResult result, HttpProbeRequest? request = null)
		=> ToolReports.Describe(request ?? ReportSamples.Request(), result, ReportSamples.Now);

	private static HttpProbeResult Completed(HttpResponse response, params HttpHop[] more)
		=> ReportSamples.Probe(HttpProbeOutcome.Completed, [ReportSamples.Hop(response: response), .. more]);

	[TestMethod]
	public void An_answer_with_a_status_of_success_is_good_and_the_headline_has_the_status_and_the_time()
	{
		ToolReport report = Describe(Completed(ReportSamples.Response()));

		Assert.AreEqual(NetworkTool.Http, report.Tool);
		Assert.AreEqual(ReportSeverity.Good, report.Severity);
		Assert.AreEqual("example.com answered 200 OK in 130 ms.", report.Headline);
	}

	[TestMethod]
	public void A_status_without_a_reason_is_written_with_the_code_alone()
		=> Assert.AreEqual("example.com answered 204 in 130 ms.", Describe(Completed(ReportSamples.Response(204, string.Empty, body: ReportSamples.EmptyBody()))).Headline);

	[TestMethod]
	[DataRow(100, "Continue", ReportSeverity.Info, "example.com answered 100 Continue in 130 ms.")]
	[DataRow(199, "Odd", ReportSeverity.Info, "example.com answered 199 Odd in 130 ms.")]
	[DataRow(200, "OK", ReportSeverity.Good, "example.com answered 200 OK in 130 ms.")]
	[DataRow(204, "No Content", ReportSeverity.Good, "example.com answered 204 No Content in 130 ms.")]
	[DataRow(299, "Odd", ReportSeverity.Good, "example.com answered 299 Odd in 130 ms.")]
	[DataRow(300, "Multiple Choices", ReportSeverity.Warning, "example.com answered 300 Multiple Choices in 130 ms: a redirect that was not followed.")]
	[DataRow(301, "Moved Permanently", ReportSeverity.Warning, "example.com answered 301 Moved Permanently in 130 ms: a redirect that was not followed.")]
	[DataRow(399, "Odd", ReportSeverity.Warning, "example.com answered 399 Odd in 130 ms: a redirect that was not followed.")]
	[DataRow(400, "Bad Request", ReportSeverity.Warning, "example.com answered 400 Bad Request in 130 ms: the server refused the request.")]
	[DataRow(404, "Not Found", ReportSeverity.Warning, "example.com answered 404 Not Found in 130 ms: the server refused the request.")]
	[DataRow(499, "Odd", ReportSeverity.Warning, "example.com answered 499 Odd in 130 ms: the server refused the request.")]
	[DataRow(500, "Internal Server Error", ReportSeverity.Bad, "example.com answered 500 Internal Server Error in 130 ms: the server failed.")]
	[DataRow(503, "Service Unavailable", ReportSeverity.Bad, "example.com answered 503 Service Unavailable in 130 ms: the server failed.")]
	public void The_class_of_the_status_decides_how_the_answer_is_read(int status, string reason, ReportSeverity severity, string headline)
	{
		ToolReport report = Describe(Completed(ReportSamples.Response(status, reason)));

		Assert.AreEqual(severity, report.Severity);
		Assert.AreEqual(headline, report.Headline);
	}

	[TestMethod]
	public void The_status_line_of_the_response_has_the_version_the_code_and_the_reason_and_the_headers_follow_in_order()
	{
		HttpResponse response = ReportSamples.Response(headers: [new HttpHeader("Content-Type", "text/html"), new HttpHeader("Server", "nginx"), new HttpHeader("X-Trace", "1")]);

		ReportSection section = Describe(Completed(response)).Section("Response");

		Assert.AreEqual(new ReportLine("Status", "HTTP/1.1 200 OK", ReportSeverity.Good), section.Lines[0]);
		CollectionAssert.AreEqual(new[] { "Content-Type", "Server", "X-Trace" }, section.Lines.Skip(1).Take(3).Select(static line => line.Label).ToArray());
		Assert.AreEqual("nginx", section.Line("Server").Text);
	}

	[TestMethod]
	public void A_response_that_had_more_headers_than_are_kept_says_so()
	{
		ReportSection section = Describe(Completed(ReportSamples.Response(headersCut: true))).Section("Response");

		Assert.AreEqual(new ReportLine("More", "the answer had more headers than are kept"), section.Line("More"));
	}

	[TestMethod]
	public void The_request_section_says_what_was_sent_where_it_went_and_where_the_time_went()
	{
		ToolReport report = Describe(Completed(ReportSamples.Response()));
		ReportSection request = report.Section("Request");

		Assert.AreEqual(new ReportLine("Sent", "GET https://example.com/health", ReportSeverity.Info, "GET https://example.com/health"), request.Lines[0]);
		Assert.AreEqual("none besides those the probe writes itself", request.Line("Headers sent").Text);
		Assert.AreEqual("192.0.2.10", request.Line("Address").Text);
		Assert.AreEqual("connect 20 ms, send 1 ms, wait for the first byte 100 ms, download 5 ms, total 126 ms", request.Line("Time").Text);
		Assert.IsFalse(request.Lines.Any(static line => line.Label == "Body sent"));
		Assert.IsFalse(request.Lines.Any(static line => line.Label == "Total"), "One request has no total over all requests.");
	}

	[TestMethod]
	public void The_names_of_the_headers_that_were_sent_are_listed_and_their_values_are_not()
	{
		HttpProbeRequest sent = ReportSamples.Request(headers: [new HttpHeader("Authorization", "Bearer abc.def.ghi"), new HttpHeader("Accept", "application/json")]);

		ToolReport report = Describe(Completed(ReportSamples.Response()), sent);

		Assert.AreEqual("Authorization, Accept", report.Line("Headers sent").Text);
		Assert.DoesNotContain("abc.def.ghi", report.ToText());
		Assert.DoesNotContain("abc.def.ghi", report.ToCopyText());
	}

	[TestMethod]
	public void The_size_of_the_body_that_was_sent_is_said_and_the_body_is_not_shown()
	{
		HttpProbeRequest sent = ReportSamples.Request(method: "POST", body: "{\"password\":\"hunter2\"}");

		ToolReport report = Describe(Completed(ReportSamples.Response()), sent);

		Assert.AreEqual("22 bytes", report.Line("Body sent").Text);
		Assert.DoesNotContain("hunter2", report.ToText());
	}

	[TestMethod]
	public void A_timing_that_did_not_happen_is_left_out_of_the_line_of_the_time()
	{
		HttpHop hop = ReportSamples.Hop(response: ReportSamples.Response()) with { Timings = new HttpTimings(TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, ReportSamples.Ms(7), TimeSpan.Zero, ReportSamples.Ms(7)) };

		ToolReport report = Describe(ReportSamples.Probe(HttpProbeOutcome.Completed, hop));

		Assert.AreEqual("wait for the first byte 7 ms, total 7 ms", report.Line("Time").Text);
	}

	[TestMethod]
	public void A_value_of_a_header_that_may_be_a_secret_is_on_the_screen_and_masked_in_the_copy()
	{
		HttpResponse response = ReportSamples.Response(headers:
		[
			new HttpHeader("Set-Cookie", "session=s3cr3t; HttpOnly"),
			new HttpHeader("X-Api-Key", "k-12345"),
			new HttpHeader("Content-Type", "text/plain"),
		]);

		ToolReport report = Describe(Completed(response));

		Assert.Contains("session=s3cr3t", report.ToText());
		Assert.Contains("k-12345", report.ToText());
		Assert.DoesNotContain("s3cr3t", report.ToCopyText());
		Assert.DoesNotContain("k-12345", report.ToCopyText());
		Assert.Contains("Set-Cookie: ***", report.ToCopyText());
		Assert.Contains("X-Api-Key: ***", report.ToCopyText());
		Assert.Contains("Content-Type: text/plain", report.ToCopyText());
	}

	[TestMethod]
	public void The_query_of_a_location_header_is_dropped_in_the_copy()
	{
		HttpResponse response = ReportSamples.Response(302, "Found", [new HttpHeader("Location", "https://example.com/cb?code=abc123&state=x"), new HttpHeader("Content-Location", "/a?b=1")]);

		ToolReport report = Describe(Completed(response));

		Assert.Contains("code=abc123", report.ToText());
		Assert.DoesNotContain("abc123", report.ToCopyText());
		Assert.Contains("Location: https://example.com/cb?***", report.ToCopyText());
		Assert.Contains("Content-Location: /a?***", report.ToCopyText());
	}

	[TestMethod]
	public void The_address_of_a_request_has_its_secrets_redacted_in_the_copy_and_shown_in_full_on_the_screen()
	{
		string url = "https://example.com/reset/9f8e7d6c5b4a39281706f5e4d3c2b1a0?access_token=abc123&page=2";
		HttpHop hop = ReportSamples.Hop(url: url, response: ReportSamples.Response());

		ToolReport report = Describe(ReportSamples.Probe(HttpProbeOutcome.Completed, hop), ReportSamples.Request(url));

		Assert.Contains("access_token=abc123", report.ToText());
		Assert.DoesNotContain("abc123", report.ToCopyText());
		Assert.DoesNotContain("9f8e7d6c5b4a39281706f5e4d3c2b1a0", report.ToCopyText());
		Assert.Contains("access_token=***", report.ToCopyText());
	}

	[TestMethod]
	public void The_headline_names_the_host_and_never_the_address_with_its_path_and_query()
	{
		string url = "https://example.com/reset/9f8e7d6c5b4a39281706f5e4d3c2b1a0?access_token=abc123";
		HttpHop hop = ReportSamples.Hop(url: url, response: ReportSamples.Response());

		ToolReport report = Describe(ReportSamples.Probe(HttpProbeOutcome.Completed, hop), ReportSamples.Request(url));

		Assert.DoesNotContain("abc123", report.Headline);
		Assert.DoesNotContain("reset", report.Headline);
	}

	[TestMethod]
	public void The_body_of_an_answer_is_a_section_that_is_shown_and_not_copied()
	{
		HttpResponse response = ReportSamples.Response(body: ReportSamples.TextBody("line one\nline two\n"));

		ToolReport report = Describe(Completed(response));
		ReportSection body = report.Section("Body");

		Assert.IsTrue(body.NotCopied);
		Assert.AreEqual(new ReportLine(string.Empty, "line one"), body.Lines[0]);
		Assert.AreEqual(new ReportLine(string.Empty, "line two"), body.Lines[1]);
		Assert.AreEqual(2, body.Lines.Count);
		Assert.Contains("line one", report.ToText());
		Assert.DoesNotContain("line one", report.ToCopyText());
		Assert.Contains(ToolReport.NotCopiedNote, report.ToCopyText());
	}

	[TestMethod]
	public void A_body_that_is_not_text_is_its_first_bytes_in_hexadecimal()
	{
		ReportSection body = Describe(Completed(ReportSamples.Response(body: ReportSamples.BinaryBody("89 50 4E 47")))).Section("Body");

		Assert.AreEqual(new ReportLine("First bytes (hex)", "89 50 4E 47"), body.Lines.Single());
		Assert.IsTrue(body.NotCopied);
	}

	[TestMethod]
	public void A_body_that_is_not_text_is_shown_as_bytes_whatever_text_it_carries()
	{
		HttpBody body = new(HttpBodyFraming.ContentLength, 4, 4, HttpBodyEnd.Complete, false, "a text that is not shown", "89 50 4E 47");

		ReportSection section = Describe(Completed(ReportSamples.Response(body: body))).Section("Body");

		Assert.AreEqual(new ReportLine("First bytes (hex)", "89 50 4E 47"), section.Lines.Single());
	}

	[TestMethod]
	public void An_answer_without_a_body_has_no_body_section_and_says_so_in_the_response()
	{
		ToolReport report = Describe(Completed(ReportSamples.Response(204, "No Content", body: ReportSamples.EmptyBody())));

		Assert.IsFalse(report.Sections.Any(static section => section.Title == "Body"));
		Assert.AreEqual(new ReportLine("Body", "no body goes with this answer"), report.Section("Response").Line("Body"));
	}

	[TestMethod]
	public void What_was_read_of_the_body_is_counted_and_its_end_is_said()
	{
		ReportLine complete = Describe(Completed(ReportSamples.Response(body: ReportSamples.TextBody("hello")))).Section("Response").Line("Body");
		ReportLine cut = Describe(Completed(ReportSamples.Response(body: ReportSamples.TextBody("hello", HttpBodyEnd.LimitReached)))).Section("Response").Line("Body");
		ReportLine lost = Describe(Completed(ReportSamples.Response(body: ReportSamples.TextBody("hello", HttpBodyEnd.ConnectionLost)))).Section("Response").Line("Body");
		ReportLine chunked = Describe(Completed(ReportSamples.Response(body: ReportSamples.TextBody("hello", framing: HttpBodyFraming.Chunked)))).Section("Response").Line("Body");

		Assert.AreEqual(new ReportLine("Body", "5 bytes read of 5; the headers gave the length; complete", ReportSeverity.Info), complete);
		Assert.AreEqual(new ReportLine("Body", "5 bytes read of 5; the headers gave the length; stopped at the limit: the rest was not read", ReportSeverity.Warning), cut);
		Assert.AreEqual(ReportSeverity.Bad, lost.Severity);
		Assert.Contains("the connection was lost before the end", lost.Text);
		Assert.Contains("in chunks", chunked.Text);
	}

	[TestMethod]
	[DataRow(HttpBodyFraming.ContentLength, HttpBodyEnd.Complete, "the headers gave the length; complete", ReportSeverity.Info)]
	[DataRow(HttpBodyFraming.Chunked, HttpBodyEnd.Complete, "in chunks; complete", ReportSeverity.Info)]
	[DataRow(HttpBodyFraming.UntilClose, HttpBodyEnd.Complete, "until the server closed the connection; complete", ReportSeverity.Info)]
	[DataRow(HttpBodyFraming.ContentLength, HttpBodyEnd.LimitReached, "the headers gave the length; stopped at the limit: the rest was not read", ReportSeverity.Warning)]
	[DataRow(HttpBodyFraming.ContentLength, HttpBodyEnd.ConnectionLost, "the headers gave the length; the connection was lost before the end", ReportSeverity.Bad)]
	[DataRow(HttpBodyFraming.ContentLength, HttpBodyEnd.TimedOut, "the headers gave the length; timed out before the end", ReportSeverity.Bad)]
	[DataRow(HttpBodyFraming.ContentLength, HttpBodyEnd.Malformed, "the headers gave the length; the server framed the body in a way that is not valid", ReportSeverity.Bad)]
	public void Every_framing_and_every_end_of_a_body_has_its_words_and_its_color(HttpBodyFraming framing, HttpBodyEnd end, string words, ReportSeverity severity)
	{
		HttpBody body = new(framing, 5, 5, end, true, "hello", null);

		ReportLine line = Describe(Completed(ReportSamples.Response(body: body))).Section("Response").Line("Body");

		Assert.AreEqual(new ReportLine("Body", "5 bytes read of 5; " + words, severity), line);
	}

	[TestMethod]
	public void A_body_that_has_nothing_to_show_makes_no_body_section()
	{
		HttpBody emptyText = new(HttpBodyFraming.ContentLength, 0, 0, HttpBodyEnd.Complete, true, string.Empty, null);
		HttpBody emptyHex = new(HttpBodyFraming.ContentLength, 0, 0, HttpBodyEnd.Complete, false, null, string.Empty);

		Assert.IsFalse(Describe(Completed(ReportSamples.Response(body: emptyText))).Sections.Any(static section => section.Title == "Body"));
		Assert.IsFalse(Describe(Completed(ReportSamples.Response(body: emptyHex))).Sections.Any(static section => section.Title == "Body"));
	}

	[TestMethod]
	public void A_redirect_that_was_followed_makes_a_pair_of_sections_for_each_request_and_says_so_in_the_headline()
	{
		HttpHop first = ReportSamples.Hop(
			url: "http://example.com/",
			response: ReportSamples.Response(301, "Moved Permanently", [new HttpHeader("Location", "https://example.com/")], ReportSamples.EmptyBody()),
			redirect: new HttpRedirect(HttpRedirectDecision.Followed, "https://example.com/"));
		HttpHop second = ReportSamples.Hop(url: "https://example.com/", response: ReportSamples.Response());

		ToolReport report = Describe(ReportSamples.Probe(HttpProbeOutcome.Completed, first, second));

		Assert.AreEqual(ReportSeverity.Good, report.Severity);
		Assert.AreEqual("example.com answered 200 OK in 260 ms, after 1 redirect.", report.Headline);
		CollectionAssert.AreEqual(
			new[] { "Request 1 of 2", "Response 1 of 2", "Request 2 of 2", "Response 2 of 2", "Body" },
			report.Sections.Select(static section => section.Title).ToArray());
		Assert.AreEqual("it was followed: https://example.com/", report.Section("Request 1 of 2").Line("Redirect").Text);
		Assert.AreEqual("260 ms for all requests", report.Section("Request 2 of 2").Line("Total").Text);
		Assert.IsFalse(report.Section("Request 1 of 2").Lines.Any(static line => line.Label == "Total"));
	}

	[TestMethod]
	public void The_headers_and_the_body_that_a_person_wrote_are_said_for_the_first_request_only()
	{
		HttpProbeRequest sent = ReportSamples.Request(method: "POST", headers: [new HttpHeader("Accept", "application/json")], body: "{}");
		HttpHop first = ReportSamples.Hop(
			url: "http://example.com/",
			response: ReportSamples.Response(307, "Temporary Redirect", [new HttpHeader("Location", "https://example.com/")], ReportSamples.EmptyBody()),
			redirect: new HttpRedirect(HttpRedirectDecision.Followed, "https://example.com/"));
		HttpHop second = ReportSamples.Hop(url: "https://example.com/", response: ReportSamples.Response());

		ToolReport report = Describe(ReportSamples.Probe(HttpProbeOutcome.Completed, first, second), sent);

		Assert.AreEqual("Accept", report.Section("Request 1 of 2").Line("Headers sent").Text);
		Assert.AreEqual("2 bytes", report.Section("Request 1 of 2").Line("Body sent").Text);
		Assert.IsFalse(report.Section("Request 2 of 2").Lines.Any(static line => line.Label is "Headers sent" or "Body sent"));
	}

	[TestMethod]
	public void Only_the_body_of_the_last_answer_is_shown()
	{
		HttpHop first = ReportSamples.Hop(response: ReportSamples.Response(302, "Found", [new HttpHeader("Location", "/b")], ReportSamples.TextBody("redirect body")), redirect: new HttpRedirect(HttpRedirectDecision.Followed, "https://example.com/b"));
		HttpHop second = ReportSamples.Hop(url: "https://example.com/b", response: ReportSamples.Response(body: ReportSamples.TextBody("final body")));

		ToolReport report = Describe(ReportSamples.Probe(HttpProbeOutcome.Completed, first, second));

		Assert.Contains("final body", report.Section("Body").Lines.Single().Text);
		Assert.DoesNotContain("redirect body", report.ToText());
	}

	[TestMethod]
	public void A_redirect_that_the_probe_refused_is_bad_and_says_which_rule_refused_it()
	{
		HttpHop hop = ReportSamples.Hop(
			response: ReportSamples.Response(302, "Found", [new HttpHeader("Location", "http://169.254.169.254/latest?token=abc")], ReportSamples.EmptyBody()),
			redirect: new HttpRedirect(HttpRedirectDecision.RefusedLocalNetwork, "http://169.254.169.254/latest?token=abc"));

		ToolReport report = Describe(ReportSamples.Probe(HttpProbeOutcome.RedirectRefused, hop));

		Assert.AreEqual(ReportSeverity.Bad, report.Severity);
		Assert.AreEqual("A redirect from example.com was refused: it leads from the internet into this computer or its local network.", report.Headline);
		Assert.AreEqual(ReportSeverity.Warning, report.Line("Redirect").Severity);
		Assert.Contains("token=abc", report.ToText());
		Assert.DoesNotContain("token=abc", report.ToCopyText());
	}

	[TestMethod]
	[DataRow(HttpRedirectDecision.NotFollowed, "following redirects is switched off")]
	[DataRow(HttpRedirectDecision.TooMany, "the limit of redirects was reached")]
	[DataRow(HttpRedirectDecision.RefusedLocation, "the Location is missing or is not an address that the probe accepts")]
	[DataRow(HttpRedirectDecision.RefusedScheme, "the address has a scheme other than http and https")]
	[DataRow(HttpRedirectDecision.RefusedDowngrade, "it leads from https to http")]
	[DataRow(HttpRedirectDecision.RefusedLoop, "the same method and address were requested before")]
	[DataRow(HttpRedirectDecision.RefusedLocalNetwork, "it leads from the internet into this computer or its local network")]
	public void Every_decision_about_a_redirect_has_its_own_words(HttpRedirectDecision decision, string words)
	{
		HttpHop hop = ReportSamples.Hop(response: ReportSamples.Response(302, "Found", [], ReportSamples.EmptyBody()), redirect: new HttpRedirect(decision, null));

		ToolReport report = Describe(ReportSamples.Probe(HttpProbeOutcome.RedirectRefused, hop));

		Assert.Contains(words, report.Headline);
		Assert.AreEqual($"{words}: no usable address", report.Line("Redirect").Text);
	}

	[TestMethod]
	public void A_probe_that_followed_too_many_redirects_says_that_the_limit_was_passed()
	{
		HttpHop hop = ReportSamples.Hop(response: ReportSamples.Response(302, "Found", [], ReportSamples.EmptyBody()), redirect: new HttpRedirect(HttpRedirectDecision.TooMany, "https://example.com/again"));

		ToolReport report = Describe(ReportSamples.Probe(HttpProbeOutcome.TooManyRedirects, hop));

		Assert.AreEqual(ReportSeverity.Bad, report.Severity);
		Assert.AreEqual("example.com redirected more often than the limit allows.", report.Headline);
	}

	[TestMethod]
	public void A_header_that_was_not_sent_to_another_origin_is_named()
	{
		HttpHop hop = ReportSamples.Hop(response: ReportSamples.Response(), withheld: ["Authorization", "Cookie"]);

		ToolReport report = Describe(ReportSamples.Probe(HttpProbeOutcome.Completed, hop));

		Assert.AreEqual("Authorization, Cookie: this request went to another origin than the one before it", report.Line("Not sent").Text);
	}

	[TestMethod]
	public void A_name_that_was_not_resolved_is_bad()
	{
		HttpHop hop = ReportSamples.Hop(url: "https://nosuch.example/", outcome: HttpProbeOutcome.ResolveFailed, resolution: NameResolution.NotFound, phase: HttpPhase.Resolve, attempts: []) with { Address = null };

		ToolReport report = Describe(ReportSamples.Probe(HttpProbeOutcome.ResolveFailed, hop), ReportSamples.Request("https://nosuch.example/"));

		Assert.AreEqual(ReportSeverity.Bad, report.Severity);
		Assert.AreEqual("nosuch.example cannot be reached: the name was not resolved (the name does not exist).", report.Headline);
		Assert.AreEqual("while finding the address", report.Line("Stopped").Text);
		Assert.AreEqual(new ReportLine("Name lookup", "the name does not exist", ReportSeverity.Bad), report.Line("Name lookup"));
	}

	[TestMethod]
	public void A_server_that_could_not_be_connected_to_has_a_line_for_every_attempt()
	{
		HttpHop hop = ReportSamples.Hop(outcome: HttpProbeOutcome.ConnectFailed, phase: HttpPhase.Connect, attempts: [ReportSamples.Attempt(ReportSamples.V4, TcpAttemptOutcome.Refused, 1), ReportSamples.Attempt(ReportSamples.V6, TcpAttemptOutcome.TimedOut, 5000)]);

		ToolReport report = Describe(ReportSamples.Probe(HttpProbeOutcome.ConnectFailed, hop));

		Assert.AreEqual("example.com cannot be reached: no address accepted a connection.", report.Headline);
		Assert.AreEqual("refused after 1 ms: nothing listens on the port, or a firewall rejects it", report.Line("Connection 192.0.2.10").Text);
		Assert.AreEqual("no answer after 5.0 s: a firewall may drop the packets", report.Line("Connection 2001:db8::10").Text);
	}

	[TestMethod]
	public void A_certificate_that_was_not_accepted_says_why_and_that_nothing_was_sent()
	{
		HttpTlsInfo tls = ReportSamples.HttpTls(accepted: false, problems: TlsCertificateProblems.UnknownAuthority, protocol: TlsProtocolVersion.Unknown);
		HttpHop hop = ReportSamples.Hop(outcome: HttpProbeOutcome.TlsFailed, tls: tls, phase: HttpPhase.Handshake);

		ToolReport report = Describe(ReportSamples.Probe(HttpProbeOutcome.TlsFailed, hop));

		Assert.AreEqual(ReportSeverity.Bad, report.Severity);
		Assert.StartsWith("The TLS connection to example.com failed: FilenQ would not accept the certificate: ", report.Headline);
		Assert.EndsWith(". Nothing was sent.", report.Headline);
		Assert.AreEqual(ReportSeverity.Bad, report.Line("Problem").Severity);
		Assert.IsFalse(report.Lines().Any(static line => line.Label == "TLS"), "No version of TLS was negotiated.");
	}

	[TestMethod]
	public void A_handshake_that_failed_without_a_verdict_on_the_certificate_says_what_the_system_said()
	{
		HttpHop hop = ReportSamples.Hop(outcome: HttpProbeOutcome.TlsFailed, phase: HttpPhase.Handshake, failureDetail: "the server does not speak TLS");

		ToolReport report = Describe(ReportSamples.Probe(HttpProbeOutcome.TlsFailed, hop));

		Assert.AreEqual("The TLS connection to example.com failed: the server does not speak TLS. Nothing was sent.", report.Headline);
	}

	[TestMethod]
	public void A_handshake_that_failed_after_a_certificate_without_problems_says_what_the_system_said()
	{
		HttpTlsInfo tls = ReportSamples.HttpTls(accepted: false, problems: TlsCertificateProblems.None, protocol: TlsProtocolVersion.Unknown);
		HttpHop hop = ReportSamples.Hop(outcome: HttpProbeOutcome.TlsFailed, tls: tls, phase: HttpPhase.Handshake, failureDetail: "the server closed the connection");

		ToolReport report = Describe(ReportSamples.Probe(HttpProbeOutcome.TlsFailed, hop));

		Assert.AreEqual("The TLS connection to example.com failed: the server closed the connection. Nothing was sent.", report.Headline);
	}

	[TestMethod]
	public void A_certificate_that_was_accepted_in_spite_of_its_problems_is_not_blamed_for_a_failed_handshake()
	{
		HttpTlsInfo tls = ReportSamples.HttpTls(accepted: true, problems: TlsCertificateProblems.UnknownAuthority, protocol: TlsProtocolVersion.Unknown);
		HttpHop hop = ReportSamples.Hop(outcome: HttpProbeOutcome.TlsFailed, tls: tls, phase: HttpPhase.Handshake, failureDetail: "the server closed the connection");

		ToolReport report = Describe(ReportSamples.Probe(HttpProbeOutcome.TlsFailed, hop));

		Assert.AreEqual("The TLS connection to example.com failed: the server closed the connection. Nothing was sent.", report.Headline);
	}

	[TestMethod]
	public void A_handshake_that_failed_without_any_detail_still_says_that_it_did_not_complete()
	{
		HttpHop hop = ReportSamples.Hop(outcome: HttpProbeOutcome.TlsFailed, phase: HttpPhase.Handshake);

		ToolReport report = Describe(ReportSamples.Probe(HttpProbeOutcome.TlsFailed, hop));

		Assert.AreEqual("The TLS connection to example.com failed: the handshake did not complete. Nothing was sent.", report.Headline);
	}

	[TestMethod]
	public void A_request_that_has_nothing_more_to_say_says_only_what_was_sent()
	{
		HttpHop hop = ReportSamples.Hop(response: ReportSamples.Response(), received: string.Empty) with
		{
			Address = null,
			Timings = new HttpTimings(TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero),
		};

		ReportSection request = Describe(ReportSamples.Probe(HttpProbeOutcome.Completed, hop)).Section("Request");

		CollectionAssert.AreEqual(new[] { "Sent", "Headers sent" }, request.Lines.Select(static line => line.Label).ToArray());
	}

	[TestMethod]
	public void A_total_of_zero_is_not_written_as_a_time()
	{
		HttpHop hop = ReportSamples.Hop(response: ReportSamples.Response()) with { Timings = new HttpTimings(TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero, ReportSamples.Ms(7), TimeSpan.Zero, TimeSpan.Zero) };

		ToolReport report = Describe(ReportSamples.Probe(HttpProbeOutcome.Completed, hop));

		Assert.AreEqual("wait for the first byte 7 ms", report.Section("Request").Line("Time").Text);
	}

	[TestMethod]
	public void A_lookup_whose_time_is_not_known_says_only_that_the_name_was_resolved()
	{
		HttpHop hop = ReportSamples.Hop(response: ReportSamples.Response(), resolution: NameResolution.Resolved);

		ToolReport report = Describe(ReportSamples.Probe(HttpProbeOutcome.Completed, hop));

		Assert.AreEqual(new ReportLine("Name lookup", "resolved", ReportSeverity.Info), report.Section("Request").Line("Name lookup"));
	}

	[TestMethod]
	public void A_request_that_stopped_says_in_which_step_and_why_and_that_it_is_bad()
	{
		HttpHop hop = ReportSamples.Hop(outcome: HttpProbeOutcome.ProtocolError, phase: HttpPhase.ResponseHeaders, failureDetail: "the status line is not HTTP");

		ToolReport report = Describe(ReportSamples.Probe(HttpProbeOutcome.ProtocolError, hop));

		Assert.AreEqual(new ReportLine("Stopped", "while waiting for the answer: the status line is not HTTP", ReportSeverity.Bad), report.Section("Request").Line("Stopped"));
	}

	[TestMethod]
	public void A_handshake_that_showed_no_certificate_has_no_lines_about_one()
	{
		HttpTlsInfo tls = ReportSamples.HttpTls(accepted: false, problems: TlsCertificateProblems.NotPresented, protocol: TlsProtocolVersion.Unknown, chain: []);
		HttpHop hop = ReportSamples.Hop(outcome: HttpProbeOutcome.TlsFailed, tls: tls, phase: HttpPhase.Handshake);

		ToolReport report = Describe(ReportSamples.Probe(HttpProbeOutcome.TlsFailed, hop));

		Assert.IsFalse(report.Lines().Any(static line => line.Label is "Certificate" or "Valid" or "Fingerprint (pin)"));
		Assert.AreEqual("the server presented no certificate", report.Line("Problem").Text);
	}

	[TestMethod]
	public void The_name_that_a_certificate_does_not_list_is_the_name_of_the_server_that_was_asked()
	{
		HttpTlsInfo tls = ReportSamples.HttpTls(accepted: false, problems: TlsCertificateProblems.NameMismatch, protocol: TlsProtocolVersion.Unknown);
		HttpHop hop = ReportSamples.Hop(url: "https://www.example.org/x", outcome: HttpProbeOutcome.TlsFailed, tls: tls, phase: HttpPhase.Handshake);

		ToolReport report = Describe(ReportSamples.Probe(HttpProbeOutcome.TlsFailed, hop));

		Assert.Contains("does not list the name www.example.org;", report.Line("Problem").Text);
	}

	[TestMethod]
	[DataRow(199, ReportSeverity.Info)]
	[DataRow(200, ReportSeverity.Good)]
	[DataRow(299, ReportSeverity.Good)]
	[DataRow(300, ReportSeverity.Warning)]
	[DataRow(399, ReportSeverity.Warning)]
	[DataRow(400, ReportSeverity.Warning)]
	[DataRow(499, ReportSeverity.Warning)]
	[DataRow(500, ReportSeverity.Bad)]
	[DataRow(599, ReportSeverity.Bad)]
	public void The_status_line_of_a_response_has_the_color_of_the_class_of_its_status(int status, ReportSeverity severity)
		=> Assert.AreEqual(severity, Describe(Completed(ReportSamples.Response(status, "Reason"))).Section("Response").Lines[0].Severity);

	[TestMethod]
	public void A_status_line_without_a_reason_has_no_space_at_its_end()
		=> Assert.AreEqual("HTTP/1.1 204", Describe(Completed(ReportSamples.Response(204, string.Empty, body: ReportSamples.EmptyBody()))).Section("Response").Lines[0].Text);

	[TestMethod]
	public void The_expiry_of_a_certificate_that_has_passed_is_compared_with_the_time_of_the_probe()
	{
		TlsCertificateInfo expired = ReportSamples.Certificate(validFrom: TimeSpan.FromDays(-400), validFor: TimeSpan.FromDays(-35));
		HttpTlsInfo tls = ReportSamples.HttpTls(accepted: false, problems: TlsCertificateProblems.OutsideValidity, protocol: TlsProtocolVersion.Unknown, chain: [expired]);
		HttpHop hop = ReportSamples.Hop(outcome: HttpProbeOutcome.TlsFailed, tls: tls, phase: HttpPhase.Handshake);

		ToolReport report = Describe(ReportSamples.Probe(HttpProbeOutcome.TlsFailed, hop));

		Assert.Contains("the certificate expired on 2026-10-24 12:00:00 UTC", report.Headline);
	}

	[TestMethod]
	public void The_tls_of_a_request_that_was_made_is_a_line_with_the_version_the_cipher_and_the_protocol_and_the_certificate_in_short()
	{
		HttpHop hop = ReportSamples.Hop(response: ReportSamples.Response(), tls: ReportSamples.HttpTls());

		ToolReport report = Describe(ReportSamples.Probe(HttpProbeOutcome.Completed, hop));

		Assert.AreEqual("TLS 1.3, TLS_AES_256_GCM_SHA384, application protocol http/1.1", report.Line("TLS").Text);
		Assert.AreEqual("CN=example.com, issued by CN=Example CA", report.Line("Certificate").Text);
		Assert.AreEqual(ReportSeverity.Info, report.Line("Valid").Severity);
		Assert.AreEqual("SHA256:" + new string('A', 43), report.Line("Fingerprint (pin)").Text);
	}

	[TestMethod]
	public void A_request_that_timed_out_says_in_which_part()
	{
		HttpHop hop = ReportSamples.Hop(outcome: HttpProbeOutcome.TimedOut, phase: HttpPhase.ResponseHeaders);

		ToolReport report = Describe(ReportSamples.Probe(HttpProbeOutcome.TimedOut, hop));

		Assert.AreEqual(ReportSeverity.Bad, report.Severity);
		Assert.AreEqual("example.com timed out while waiting for the answer.", report.Headline);
		Assert.AreEqual("while waiting for the answer", report.Line("Stopped").Text);
	}

	[TestMethod]
	[DataRow(HttpPhase.Resolve, "finding the address")]
	[DataRow(HttpPhase.Connect, "connecting")]
	[DataRow(HttpPhase.Handshake, "making the TLS handshake")]
	[DataRow(HttpPhase.Request, "sending the request")]
	[DataRow(HttpPhase.ResponseHeaders, "waiting for the answer")]
	[DataRow(HttpPhase.ResponseBody, "reading the body")]
	public void Every_part_of_a_request_has_its_words(HttpPhase phase, string words)
	{
		HttpHop hop = ReportSamples.Hop(outcome: HttpProbeOutcome.ConnectionLost, phase: phase);

		Assert.AreEqual($"The connection to example.com was lost while {words}.", Describe(ReportSamples.Probe(HttpProbeOutcome.ConnectionLost, hop)).Headline);
	}

	[TestMethod]
	public void A_server_that_does_not_speak_http_is_said_with_what_it_sent_instead()
	{
		HttpHop hop = ReportSamples.Hop(outcome: HttpProbeOutcome.ProtocolError, phase: HttpPhase.ResponseHeaders, failureDetail: "the status line is not valid", received: "SSH-2.0-OpenSSH_9.6");

		ToolReport report = Describe(ReportSamples.Probe(HttpProbeOutcome.ProtocolError, hop));

		Assert.AreEqual("example.com did not answer in HTTP: the status line is not valid.", report.Headline);
		Assert.AreEqual(new ReportLine("Received instead", "SSH-2.0-OpenSSH_9.6", ReportSeverity.Warning), report.Line("Received instead"));
	}

	[TestMethod]
	public void A_protocol_error_without_a_detail_has_no_dangling_colon()
	{
		HttpHop hop = ReportSamples.Hop(outcome: HttpProbeOutcome.ProtocolError, phase: HttpPhase.ResponseHeaders);

		Assert.AreEqual("example.com did not answer in HTTP.", Describe(ReportSamples.Probe(HttpProbeOutcome.ProtocolError, hop)).Headline);
	}

	[TestMethod]
	public void A_request_that_stopped_without_a_part_still_says_how_it_ended()
	{
		HttpHop hop = ReportSamples.Hop(outcome: HttpProbeOutcome.ProtocolError, failureDetail: "bad framing");

		Assert.AreEqual("ProtocolError: bad framing", Describe(ReportSamples.Probe(HttpProbeOutcome.ProtocolError, hop)).Line("Stopped").Text);
	}

	[TestMethod]
	public void The_host_of_an_address_that_cannot_be_read_is_not_made_up()
	{
		HttpHop hop = ReportSamples.Hop(url: "not a url", outcome: HttpProbeOutcome.TimedOut, phase: HttpPhase.Connect);

		Assert.AreEqual("The server timed out while connecting.", Describe(ReportSamples.Probe(HttpProbeOutcome.TimedOut, hop)).Headline);
	}

	[TestMethod]
	public void An_address_of_version_6_has_its_host_in_the_headline_without_brackets()
	{
		HttpHop hop = ReportSamples.Hop(url: "http://[2001:db8::1]:8080/", response: ReportSamples.Response());

		ToolReport report = Describe(ReportSamples.Probe(HttpProbeOutcome.Completed, hop), ReportSamples.Request("http://[2001:db8::1]:8080/"));

		Assert.StartsWith("2001:db8::1 answered 200 OK", report.Headline);
	}

	[TestMethod]
	public void A_null_request_or_result_is_refused()
	{
		Assert.ThrowsExactly<ArgumentNullException>(() => ToolReports.Describe(null!, ReportSamples.Probe(HttpProbeOutcome.Completed, ReportSamples.Hop(response: ReportSamples.Response())), ReportSamples.Now));
		Assert.ThrowsExactly<ArgumentNullException>(() => ToolReports.Describe(ReportSamples.Request(), null!, ReportSamples.Now));
	}
}
