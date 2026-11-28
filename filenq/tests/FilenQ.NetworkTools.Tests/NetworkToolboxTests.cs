// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using FilenQ.NetworkTools.Dns;
using FilenQ.NetworkTools.Http;
using FilenQ.NetworkTools.Tls;
using FilenQ.NetworkTools.Workbench;

namespace FilenQ.NetworkTools.Tests;

/// <summary>The four tools run through a form against servers on the loopback address, and what a person would read and copy from the result.</summary>
[TestClass]
public sealed class NetworkToolboxTests
{
	public TestContext TestContext { get; set; } = null!;

	private Task<ToolReport> RunAsync(TcpForm form, NetworkToolbox? toolbox = null)
	{
		Assert.IsTrue(form.TryBuild(out TcpToolRequest? request, out string? problem), problem);

		return (toolbox ?? new NetworkToolbox()).RunAsync(request, TestContext.CancellationToken);
	}

	private Task<ToolReport> RunAsync(HttpForm form, NetworkToolbox? toolbox = null)
	{
		Assert.IsTrue(form.TryBuild(out HttpToolRequest? request, out string? problem), problem);

		return (toolbox ?? new NetworkToolbox()).RunAsync(request, TestContext.CancellationToken);
	}

	private Task<ToolReport> RunAsync(DnsForm form)
	{
		Assert.IsTrue(form.TryBuild(out DnsToolRequest? request, out string? problem), problem);

		return new NetworkToolbox().RunAsync(request, TestContext.CancellationToken);
	}

	private static DnsServerAction Reply(DnsServerRequest request, params string[] addresses)
		=> DnsServerAction.Reply(request.Query.ReplyWith(
			addresses.Length,
			b =>
			{
				foreach (string address in addresses)
					_ = b.Answer(1, 300, r => r.Bytes(IPAddress.Parse(address).GetAddressBytes()));
			}));

	// ---- TCP ----------------------------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task A_port_that_is_listening_is_a_good_report_and_a_closed_port_is_a_bad_one()
	{
		await using LoopbackServer server = new();

		ToolReport open = await RunAsync(new TcpForm($"127.0.0.1:{server.Port}"));
		ToolReport closed = await RunAsync(new TcpForm($"127.0.0.1:{LoopbackServer.ClosedPort()}"));

		Assert.AreEqual(NetworkTool.Tcp, open.Tool);
		Assert.AreEqual(ReportSeverity.Good, open.Severity);
		Assert.StartsWith($"127.0.0.1:{server.Port} accepted a connection in ", open.Headline);
		Assert.AreEqual(ReportSeverity.Bad, closed.Severity);
		Assert.Contains("cannot be reached: the connection was refused", closed.Headline);
	}

	[TestMethod]
	public async Task A_greeting_that_the_server_sends_first_is_read_when_the_form_asks_for_it_and_not_otherwise()
	{
		await using LoopbackServer server = new(greeting: Encoding.ASCII.GetBytes("SSH-2.0-test\r\n"));

		ToolReport asked = await RunAsync(new TcpForm($"127.0.0.1:{server.Port}", ReadBanner: true));
		ToolReport notAsked = await RunAsync(new TcpForm($"127.0.0.1:{server.Port}"));

		Assert.AreEqual("SSH-2.0-test", asked.Section("Banner").Line("Line 1").Text);
		Assert.IsFalse(notAsked.Sections.Any(static section => section.Title == "Banner"));
	}

	// ---- HTTP ---------------------------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task An_answer_is_shown_whole_and_the_copy_has_neither_its_body_nor_its_secrets()
	{
		await using HttpTestServer server = new(HttpTestReply.Ok("the body that stays on the screen", "Set-Cookie: sid=abc123; HttpOnly", "X-Request-Id: r-77"));

		ToolReport report = await RunAsync(new HttpForm($"http://127.0.0.1:{server.Port}/health?token=hunter2", Headers: "Authorization: Bearer s3cr3t-value\nAccept: text/plain"));

		Assert.AreEqual(NetworkTool.Http, report.Tool);
		Assert.AreEqual(ReportSeverity.Good, report.Severity);
		Assert.StartsWith("127.0.0.1 answered 200 OK in ", report.Headline);

		string screen = report.ToText();
		string copy = report.ToCopyText();

		Assert.Contains("the body that stays on the screen", screen);
		Assert.Contains("sid=abc123", screen);
		Assert.Contains("token=hunter2", screen);
		Assert.DoesNotContain("the body that stays on the screen", copy);
		Assert.DoesNotContain("abc123", copy);
		Assert.DoesNotContain("hunter2", copy);
		Assert.Contains("X-Request-Id: r-77", copy);
		Assert.Contains("Set-Cookie: ***", copy);
		Assert.Contains(ToolReport.NotCopiedNote, copy);

		Assert.DoesNotContain("s3cr3t-value", screen, "The value of a header that was sent is not echoed.");
		Assert.DoesNotContain("s3cr3t-value", copy);
		Assert.AreEqual("Authorization, Accept", report.Line("Headers sent").Text);
		Assert.AreEqual("Bearer s3cr3t-value", server.Requests.Single().Header("Authorization"), "The header was really sent.");
	}

	[TestMethod]
	public async Task A_redirect_to_the_same_server_is_followed_and_the_report_has_a_pair_of_sections_for_each_request()
	{
		await using HttpTestServer server = new((request, _) => request.Target == "/old"
			? HttpTestReply.Redirect(302, "/new")
			: HttpTestReply.Ok("arrived"));

		ToolReport report = await RunAsync(new HttpForm($"http://127.0.0.1:{server.Port}/old"));

		Assert.AreEqual(ReportSeverity.Good, report.Severity);
		Assert.Contains("after 1 redirect", report.Headline);
		CollectionAssert.AreEqual(
			new[] { "Request 1 of 2", "Response 1 of 2", "Request 2 of 2", "Response 2 of 2", "Body" },
			report.Sections.Select(static section => section.Title).ToArray());
	}

	[TestMethod]
	public async Task A_server_error_is_a_bad_report_with_the_body_that_the_server_sent()
	{
		await using HttpTestServer server = new(HttpTestReply.Status(503, "Service Unavailable", "try again later"));

		ToolReport report = await RunAsync(new HttpForm($"http://127.0.0.1:{server.Port}/"));

		Assert.AreEqual(ReportSeverity.Bad, report.Severity);
		Assert.Contains("answered 503 Service Unavailable", report.Headline);
		Assert.Contains("try again later", report.ToText());
	}

	[TestMethod]
	public async Task A_probe_to_a_closed_port_is_a_bad_report_that_says_what_the_connection_did()
	{
		ToolReport report = await RunAsync(new HttpForm($"http://127.0.0.1:{LoopbackServer.ClosedPort()}/"));

		Assert.AreEqual(ReportSeverity.Bad, report.Severity);
		Assert.Contains("cannot be reached: the connection was refused", report.Headline);
		Assert.Contains("while connecting", report.Line("Stopped").Text);
	}

	[TestMethod]
	public async Task The_clock_of_the_toolbox_is_the_moment_that_the_certificate_of_a_probe_is_compared_with()
	{
		X509Certificate2 root = TlsTestCertificates.SharedAuthority();
		using X509Certificate2 leaf = TlsTestCertificates.CreateServer(root, "by address", addresses: [IPAddress.Loopback], notBefore: DateTimeOffset.UtcNow.AddDays(-1), notAfter: DateTimeOffset.UtcNow.AddDays(90));

		await using HttpTestServer server = new(HttpTestReply.Ok("secure"), leaf);

		Assert.IsTrue(new HttpForm($"https://127.0.0.1:{server.Port}/").TryBuild(out HttpToolRequest? built, out string? problem), problem);

		HttpToolRequest request = built with { Options = built.Options with { RootCertificates = [TlsTestCertificates.PublicPart(root)] } };
		NetworkToolbox early = new(new TcpChecker(), new TlsInspector(), new HttpProbe(), new DnsClient(), new ClockAt(DateTimeOffset.UtcNow));
		NetworkToolbox late = new(new TcpChecker(), new TlsInspector(), new HttpProbe(), new DnsClient(), new ClockAt(DateTimeOffset.UtcNow.AddDays(80)));

		ToolReport soon = await early.RunAsync(request, TestContext.CancellationToken);
		ToolReport later = await late.RunAsync(request, TestContext.CancellationToken);

		Assert.AreEqual(ReportSeverity.Good, soon.Severity, soon.Headline);
		Assert.Contains("days left)", soon.Line("Valid").Text);
		Assert.AreEqual(ReportSeverity.Info, soon.Line("Valid").Severity);
		Assert.AreEqual(ReportSeverity.Warning, later.Line("Valid").Severity);
		Assert.Contains("it expires soon", later.Line("Valid").Text);
	}

	// ---- TLS ----------------------------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task A_server_with_a_certificate_of_a_trusted_root_is_good_and_one_with_a_certificate_that_nobody_signed_is_bad()
	{
		X509Certificate2 root = TlsTestCertificates.SharedAuthority();
		using X509Certificate2 signed = TlsTestCertificates.CreateServer(root, "by address", addresses: [IPAddress.Loopback]);
		using X509Certificate2 selfSigned = TlsTestCertificates.CreateSelfSignedServer("self", addresses: [IPAddress.Loopback]);

		await using TlsTestServer good = new(signed);
		await using TlsTestServer bad = new(selfSigned);

		TlsToolRequest trusting = new(new NetworkTarget("127.0.0.1", good.Port), new TlsInspectionOptions { RootCertificates = [TlsTestCertificates.PublicPart(root)] });
		Assert.IsTrue(new TlsForm($"127.0.0.1:{bad.Port}").TryBuild(out TlsToolRequest? untrusting, out string? problem), problem);

		ToolReport accepted = await new NetworkToolbox().RunAsync(trusting, TestContext.CancellationToken);
		ToolReport refused = await new NetworkToolbox().RunAsync(untrusting, TestContext.CancellationToken);

		Assert.AreEqual(NetworkTool.Tls, accepted.Tool);
		Assert.AreEqual(ReportSeverity.Good, accepted.Severity, accepted.Headline);
		Assert.Contains("is accepted over TLS 1.", accepted.Headline);
		Assert.AreEqual("CN=by address", accepted.Section("Certificate of the server").Line("Subject").Text);
		Assert.AreEqual(ReportSeverity.Bad, refused.Severity);
		Assert.Contains("FilenQ would not accept this certificate", refused.Headline);
		Assert.Contains("does not lead to an authority", refused.Headline);
	}

	[TestMethod]
	public async Task A_pin_that_does_not_match_is_refused_and_the_one_that_matches_is_accepted()
	{
		using X509Certificate2 selfSigned = TlsTestCertificates.CreateSelfSignedServer("self", addresses: [IPAddress.Loopback]);

		await using TlsTestServer server = new(selfSigned);

		string right = TlsCertificateFingerprint.Compute(selfSigned.RawData);
		string wrong = TlsCertificateFingerprint.Prefix + new string('A', 43);

		Assert.IsTrue(new TlsForm($"127.0.0.1:{server.Port}", Pin: right).TryBuild(out TlsToolRequest? matching, out string? problem), problem);
		Assert.IsTrue(new TlsForm($"127.0.0.1:{server.Port}", Pin: wrong).TryBuild(out TlsToolRequest? mismatching, out problem), problem);

		ToolReport accepted = await new NetworkToolbox().RunAsync(matching, TestContext.CancellationToken);
		ToolReport refused = await new NetworkToolbox().RunAsync(mismatching, TestContext.CancellationToken);

		Assert.AreEqual(ReportSeverity.Good, accepted.Severity, accepted.Headline);
		Assert.AreEqual(ReportSeverity.Bad, refused.Severity);
		Assert.Contains("only a pinned certificate is accepted", refused.Headline);
	}

	[TestMethod]
	public async Task A_server_that_does_not_speak_tls_is_a_bad_report_and_not_an_exception()
	{
		await using LoopbackServer server = new();

		TlsToolRequest request = new(new NetworkTarget("127.0.0.1", server.Port), new TlsInspectionOptions { HandshakeTimeout = TimeSpan.FromMilliseconds(400) });

		ToolReport report = await new NetworkToolbox().RunAsync(request, TestContext.CancellationToken);

		Assert.AreEqual(ReportSeverity.Bad, report.Severity);
		Assert.Contains("handshake", report.Headline);
	}

	// ---- DNS ----------------------------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task A_name_server_answers_and_the_records_are_in_the_report_as_lines_of_a_zone_file()
	{
		await using ScriptedDnsServer server = ScriptedDnsServer.Start(request => Reply(request, "192.0.2.7", "192.0.2.8"));

		ToolReport report = await RunAsync(new DnsForm("example.com", Server: server.Endpoint.ToString()));

		Assert.AreEqual(NetworkTool.Dns, report.Tool);
		Assert.AreEqual(ReportSeverity.Good, report.Severity);
		Assert.StartsWith($"example.com. A: 2 records from {server.Endpoint} over UDP in ", report.Headline);
		CollectionAssert.AreEqual(
			new[] { "example.com.\t300\tIN\tA\t192.0.2.7", "example.com.\t300\tIN\tA\t192.0.2.8" },
			report.Section("Answer (2)").Lines.Select(static line => line.Text).ToArray());
		Assert.AreEqual(server.Endpoint.ToString(), report.Section("Exchanges").Lines.Single().Label);
	}

	[TestMethod]
	public async Task A_server_that_is_silent_is_a_bad_report_after_the_time_that_was_given()
	{
		await using ScriptedDnsServer server = ScriptedDnsServer.Start(static _ => DnsServerAction.Reply());

		Assert.IsTrue(new DnsForm("example.com", Server: server.Endpoint.ToString()).TryBuild(out DnsToolRequest? built, out string? problem), problem);

		DnsToolRequest request = built with { Options = built.Options with { AttemptTimeout = TimeSpan.FromMilliseconds(300), TotalTimeout = TimeSpan.FromSeconds(10) } };

		ToolReport report = await new NetworkToolbox().RunAsync(request, TestContext.CancellationToken);

		Assert.AreEqual(ReportSeverity.Bad, report.Severity);
		Assert.IsGreaterThanOrEqualTo(1, report.Section("Exchanges").Lines.Count);
	}

	// ---- the toolbox itself -------------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task A_check_that_is_cancelled_ends_with_the_exception_of_cancellation_and_not_with_a_report()
	{
		await using LoopbackServer server = new();
		using CancellationTokenSource cancelled = new();

		await cancelled.CancelAsync();

		Assert.IsTrue(new TcpForm($"127.0.0.1:{server.Port}").TryBuild(out TcpToolRequest? request, out string? problem), problem);

		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => new NetworkToolbox().RunAsync(request, cancelled.Token));
	}

	[TestMethod]
	public async Task An_inspection_that_is_cancelled_ends_with_the_exception_of_cancellation()
	{
		await using LoopbackServer server = new();
		using CancellationTokenSource cancelled = new();

		await cancelled.CancelAsync();

		TlsToolRequest request = new(new NetworkTarget("127.0.0.1", server.Port), new TlsInspectionOptions { HandshakeTimeout = TimeSpan.FromMilliseconds(400) });

		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => new NetworkToolbox().RunAsync(request, cancelled.Token));
	}

	[TestMethod]
	public async Task A_probe_that_is_cancelled_ends_with_the_exception_of_cancellation()
	{
		await using HttpTestServer server = new(HttpTestReply.Ok("x"));
		using CancellationTokenSource cancelled = new();

		await cancelled.CancelAsync();

		Assert.IsTrue(new HttpForm($"http://127.0.0.1:{server.Port}/").TryBuild(out HttpToolRequest? request, out string? problem), problem);

		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => new NetworkToolbox().RunAsync(request, cancelled.Token));
	}

	[TestMethod]
	public async Task A_query_that_is_cancelled_ends_with_the_exception_of_cancellation()
	{
		await using ScriptedDnsServer server = ScriptedDnsServer.Start(static request => Reply(request, "192.0.2.7"));
		using CancellationTokenSource cancelled = new();

		await cancelled.CancelAsync();

		Assert.IsTrue(new DnsForm("example.com", Server: server.Endpoint.ToString()).TryBuild(out DnsToolRequest? request, out string? problem), problem);

		_ = await Assert.ThrowsAsync<OperationCanceledException>(() => new NetworkToolbox().RunAsync(request, cancelled.Token));
	}

	[TestMethod]
	public async Task A_missing_request_is_refused_by_every_tool()
	{
		NetworkToolbox toolbox = new();

		await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => toolbox.RunAsync((TcpToolRequest)null!));
		await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => toolbox.RunAsync((TlsToolRequest)null!));
		await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => toolbox.RunAsync((HttpToolRequest)null!));
		await Assert.ThrowsExactlyAsync<ArgumentNullException>(() => toolbox.RunAsync((DnsToolRequest)null!));
	}

	[TestMethod]
	public void A_toolbox_is_not_made_without_one_of_its_tools()
	{
		TcpChecker tcp = new();
		TlsInspector tls = new();
		HttpProbe http = new();
		DnsClient dns = new();

		Assert.ThrowsExactly<ArgumentNullException>(() => new NetworkToolbox(null!, tls, http, dns, TimeProvider.System));
		Assert.ThrowsExactly<ArgumentNullException>(() => new NetworkToolbox(tcp, null!, http, dns, TimeProvider.System));
		Assert.ThrowsExactly<ArgumentNullException>(() => new NetworkToolbox(tcp, tls, null!, dns, TimeProvider.System));
		Assert.ThrowsExactly<ArgumentNullException>(() => new NetworkToolbox(tcp, tls, http, null!, TimeProvider.System));
		Assert.ThrowsExactly<ArgumentNullException>(() => new NetworkToolbox(tcp, tls, http, dns, null!));
	}

	[TestMethod]
	public async Task A_slot_runs_a_tool_of_the_toolbox_and_keeps_its_report()
	{
		await using LoopbackServer server = new();
		using ToolSlot slot = new(NetworkTool.Tcp);
		NetworkToolbox toolbox = new();

		Assert.IsTrue(new TcpForm($"127.0.0.1:{server.Port}").TryBuild(out TcpToolRequest? request, out string? problem), problem);

		bool started = await slot.RunAsync(token => toolbox.RunAsync(request, token));

		Assert.IsTrue(started);
		Assert.AreEqual(ReportSeverity.Good, slot.Report!.Severity);
		Assert.IsNull(slot.Problem);
	}
}
