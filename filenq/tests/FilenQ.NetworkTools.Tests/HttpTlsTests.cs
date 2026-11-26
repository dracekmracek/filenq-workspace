// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using FilenQ.NetworkTools.Http;
using FilenQ.NetworkTools.Tls;
using FilenQ.TestSupport;

namespace FilenQ.NetworkTools.Tests;

/// <summary>
/// An https request is made only to a server that proves who it is by FilenQ's rules; a server with a certificate that fails them is shown (so that its certificate can be pinned) and is not
/// given the request, which may carry a token. There is no option to go on anyway.
/// </summary>
[TestClass]
public sealed class HttpTlsTests
{
	private static readonly (string Host, string[] Addresses)[] Hosts =
	[
		("a.example", ["93.184.216.34"]),
		("app.test.local", ["93.184.216.35"]),
		("other.test.local", ["93.184.216.36"]),
	];

	private static readonly HttpHeader[] Token = [new("Authorization", "Bearer secret-token")];

	public TestContext TestContext { get; set; } = null!;

	private static HttpProbeOptions Trusting(X509Certificate2 root)
		=> new() { RootCertificates = [TlsTestCertificates.PublicPart(root)] };

	private static string Fingerprint(X509Certificate2 certificate)
		=> TlsCertificateFingerprint.Compute(certificate.RawData);

	private static HttpProbeRequest Request(string url, IEnumerable<HttpHeader>? headers = null, string? method = null, string? body = null)
		=> HttpProbeRequest.Create(url, method, headers, body is null ? default : Encoding.UTF8.GetBytes(body));

	private Task<HttpProbeResult> RunAsync(HttpTestServer server, string url, HttpProbeOptions options, IEnumerable<HttpHeader>? headers = null, TimeProvider? clock = null)
		=> new HttpProbe(HttpTestNetwork.Resolver(Hosts), HttpTestNetwork.ConnectorTo(server), clock ?? TimeProvider.System).ProbeAsync(Request(url, headers), options, TestContext.CancellationToken);

	/// <summary>
	/// Waits until the client has gone (the handshake of the server failed, or the client ended the connection after it) and then asserts that no request was read. The platform decides whether the server
	/// sees the handshake fail or complete before the client has judged the certificate; in both cases nothing may follow.
	/// </summary>
	private async Task AssertNothingWasSentAsync(HttpTestServer server)
	{
		Assert.IsTrue(await TestWait.UntilAsync(() => server.HandshakeFailures + server.EndedByClient >= 1, TimeSpan.FromSeconds(10), TestContext.CancellationToken), $"The client never ended the connection (accepted {server.Accepted}, handshakes {server.Handshakes}).");
		Assert.IsEmpty(server.Requests, "The request was given to a server whose certificate was not accepted.");
	}

	// ---- a certificate that passes ------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task A_request_to_a_server_with_a_trusted_certificate_is_sent_over_tls_and_the_handshake_is_described()
	{
		X509Certificate2 root = TlsTestCertificates.SharedAuthority();
		using X509Certificate2 intermediate = TlsTestCertificates.CreateIntermediate(root, "FilenQ Test Intermediate");
		using X509Certificate2 leaf = TlsTestCertificates.CreateServer(intermediate, "app.test.local", dnsNames: ["app.test.local"]);

		await using HttpTestServer server = new((request, _) => HttpTestReply.Ok(request.Header("Authorization") ?? "none"), leaf, [intermediate]);

		HttpProbeResult result = await RunAsync(server, "https://app.test.local/secret?x=1", Trusting(root), Token);

		Assert.AreEqual(HttpProbeOutcome.Completed, result.Outcome);

		HttpHop hop = result.Final;

		Assert.AreEqual("https://app.test.local/secret?x=1", hop.Url);
		Assert.AreEqual("Bearer secret-token", hop.Response!.Body.Text);
		Assert.AreEqual(IPAddress.Parse("93.184.216.35"), hop.Address);

		HttpTlsInfo tls = hop.Tls!;

		Assert.IsTrue(tls.Accepted);
		Assert.AreEqual(TlsCertificateProblems.None, tls.Problems);
		Assert.IsTrue(tls.Protocol is TlsProtocolVersion.Tls12 or TlsProtocolVersion.Tls13, $"Protocol: {tls.Protocol}");
		Assert.IsFalse(string.IsNullOrWhiteSpace(tls.CipherSuite));
		Assert.IsNull(tls.ApplicationProtocol);
		Assert.IsGreaterThanOrEqualTo(2, tls.Chain.Count);
		Assert.AreEqual(Fingerprint(leaf), tls.Chain[0].FingerprintSha256);
		Assert.AreEqual(Fingerprint(intermediate), tls.Chain[1].FingerprintSha256);
		Assert.IsGreaterThan(TimeSpan.Zero, hop.Timings.Handshake);
		Assert.IsGreaterThanOrEqualTo(hop.Timings.Handshake, hop.Timings.Total);

		CollectionAssert.AreEqual(new[] { "app.test.local" }, server.ServerNames.ToArray());
		Assert.AreEqual("app.test.local", server.Requests.Single().Header("Host"));
		Assert.AreEqual(1, server.Handshakes);
	}

	[TestMethod]
	public async Task The_one_protocol_that_is_offered_is_http_1_1_and_a_server_that_lists_more_is_asked_for_it()
	{
		X509Certificate2 root = TlsTestCertificates.SharedAuthority();
		using X509Certificate2 leaf = TlsTestCertificates.CreateServer(root, "app.test.local", dnsNames: ["app.test.local"]);

		await using HttpTestServer server = new(HttpTestReply.Ok("fine"), leaf, applicationProtocols: ["h2", "http/1.1"]);

		HttpProbeResult result = await RunAsync(server, "https://app.test.local/", Trusting(root));

		Assert.AreEqual(HttpProbeOutcome.Completed, result.Outcome);
		Assert.AreEqual("http/1.1", result.Final.Tls!.ApplicationProtocol);
	}

	[TestMethod]
	public async Task A_server_that_is_reached_by_its_address_gets_no_name_and_its_certificate_is_checked_for_the_address()
	{
		X509Certificate2 root = TlsTestCertificates.SharedAuthority();
		using X509Certificate2 leaf = TlsTestCertificates.CreateServer(root, "by address", addresses: [IPAddress.Loopback]);

		await using HttpTestServer server = new(HttpTestReply.Ok("by address"), leaf);

		HttpProbeResult result = await new HttpProbe().ProbeAsync(Request($"https://127.0.0.1:{server.Port}/"), Trusting(root), TestContext.CancellationToken);

		Assert.AreEqual(HttpProbeOutcome.Completed, result.Outcome);
		Assert.AreEqual("by address", result.Final.Response!.Body.Text);
		CollectionAssert.AreEqual(new[] { string.Empty }, server.ServerNames.ToArray(), "An address is not a name that a server is asked for.");
		Assert.AreEqual($"127.0.0.1:{server.Port}", server.Requests.Single().Header("Host"));
	}

	[TestMethod]
	public async Task A_larger_body_than_the_limit_over_tls_is_cut_at_the_limit_and_its_length_is_known()
	{
		X509Certificate2 root = TlsTestCertificates.SharedAuthority();
		using X509Certificate2 leaf = TlsTestCertificates.CreateServer(root, "app.test.local", dnsNames: ["app.test.local"]);

		await using HttpTestServer server = new(HttpTestReply.Ok(new string('x', 200_000)), leaf);

		HttpBody body = (await RunAsync(server, "https://app.test.local/", Trusting(root))).Final.Response!.Body;

		Assert.AreEqual(64 * 1024, body.BytesRead);
		Assert.AreEqual(200_000L, body.Length);
		Assert.IsTrue(body.Truncated);
	}

	// ---- a certificate that does not pass -----------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task A_self_signed_certificate_is_not_accepted_the_request_is_not_sent_and_the_certificate_is_shown()
	{
		using X509Certificate2 own = TlsTestCertificates.CreateSelfSignedServer("app.test.local", ["app.test.local"]);

		await using HttpTestServer server = new(HttpTestReply.Ok("must not be reached"), own);

		HttpProbeResult result = await RunAsync(server, "https://app.test.local/", new HttpProbeOptions(), Token);

		Assert.AreEqual(HttpProbeOutcome.TlsFailed, result.Outcome);
		Assert.HasCount(1, result.Hops);

		HttpHop hop = result.Final;

		Assert.AreEqual(HttpPhase.Handshake, hop.Phase);
		Assert.IsFalse(string.IsNullOrWhiteSpace(hop.FailureDetail));
		Assert.IsNull(hop.Response);
		Assert.IsFalse(hop.Tls!.Accepted);
		Assert.AreEqual(TlsCertificateProblems.UnknownAuthority, hop.Tls.Problems);
		Assert.AreEqual(TlsProtocolVersion.Unknown, hop.Tls.Protocol);
		Assert.HasCount(1, hop.Tls.Chain);
		Assert.AreEqual(Fingerprint(own), hop.Tls.Chain[0].FingerprintSha256, "What a server presents is what a person pins.");

		await AssertNothingWasSentAsync(server);
	}

	[TestMethod]
	public async Task A_certificate_for_another_name_is_not_accepted_and_the_request_is_not_sent()
	{
		X509Certificate2 root = TlsTestCertificates.SharedAuthority();
		using X509Certificate2 leaf = TlsTestCertificates.CreateServer(root, "other.test.local", dnsNames: ["other.test.local"]);

		await using HttpTestServer server = new(HttpTestReply.Ok("must not be reached"), leaf);

		HttpProbeResult result = await RunAsync(server, "https://app.test.local/", Trusting(root), Token);

		Assert.AreEqual(HttpProbeOutcome.TlsFailed, result.Outcome);
		Assert.AreEqual(TlsCertificateProblems.NameMismatch, result.Final.Tls!.Problems);

		await AssertNothingWasSentAsync(server);
	}

	[TestMethod]
	public async Task A_certificate_that_has_expired_is_not_accepted_and_the_request_is_not_sent()
	{
		X509Certificate2 root = TlsTestCertificates.SharedAuthority();
		using X509Certificate2 leaf = TlsTestCertificates.CreateServer(root, "app.test.local", dnsNames: ["app.test.local"], notBefore: DateTimeOffset.UtcNow.AddDays(-30), notAfter: DateTimeOffset.UtcNow.AddDays(-1));

		await using HttpTestServer server = new(HttpTestReply.Ok("must not be reached"), leaf);

		HttpProbeResult result = await RunAsync(server, "https://app.test.local/", Trusting(root), Token);

		Assert.AreEqual(HttpProbeOutcome.TlsFailed, result.Outcome);
		Assert.AreEqual(TlsCertificateProblems.OutsideValidity, result.Final.Tls!.Problems);

		await AssertNothingWasSentAsync(server);
	}

	[TestMethod]
	public async Task The_validity_of_a_certificate_is_judged_by_the_clock_of_the_probe()
	{
		X509Certificate2 root = TlsTestCertificates.SharedAuthority();
		using X509Certificate2 leaf = TlsTestCertificates.CreateServer(root, "app.test.local", dnsNames: ["app.test.local"]);

		await using HttpTestServer server = new(HttpTestReply.Ok("must not be reached"), leaf);

		HttpProbeResult result = await RunAsync(server, "https://app.test.local/", Trusting(root), clock: new ClockAt(DateTimeOffset.UtcNow.AddDays(200)));

		Assert.AreEqual(HttpProbeOutcome.TlsFailed, result.Outcome);
		Assert.AreEqual(TlsCertificateProblems.OutsideValidity, result.Final.Tls!.Problems);

		await AssertNothingWasSentAsync(server);
	}

	[TestMethod]
	public async Task A_certificate_that_is_not_for_servers_is_not_accepted()
	{
		X509Certificate2 root = TlsTestCertificates.SharedAuthority();
		using X509Certificate2 leaf = TlsTestCertificates.CreateServer(root, "app.test.local", dnsNames: ["app.test.local"], serverAuthentication: false);

		await using HttpTestServer server = new(HttpTestReply.Ok("must not be reached"), leaf);

		HttpProbeResult result = await RunAsync(server, "https://app.test.local/", Trusting(root));

		Assert.AreEqual(HttpProbeOutcome.TlsFailed, result.Outcome);
		Assert.IsTrue(result.Final.Tls!.Problems.HasFlag(TlsCertificateProblems.Untrustworthy), $"Problems: {result.Final.Tls.Problems}");

		await AssertNothingWasSentAsync(server);
	}

	[TestMethod]
	public async Task A_pinned_certificate_is_accepted_whatever_its_chain_and_only_that_one_is()
	{
		using X509Certificate2 own = TlsTestCertificates.CreateSelfSignedServer("self.test.local", ["self.test.local"]);
		using X509Certificate2 other = TlsTestCertificates.CreateSelfSignedServer("other.test.local", ["other.test.local"]);

		await using HttpTestServer server = new(HttpTestReply.Ok("pinned"), own);

		HttpProbeResult wrong = await RunAsync(server, "https://app.test.local/", new HttpProbeOptions { PinnedFingerprints = [Fingerprint(other)], ServerName = "self.test.local" }, Token);
		HttpProbeResult right = await RunAsync(server, "https://app.test.local/", new HttpProbeOptions { PinnedFingerprints = [Fingerprint(own)], ServerName = "self.test.local" }, Token);

		Assert.AreEqual(HttpProbeOutcome.TlsFailed, wrong.Outcome);
		Assert.AreEqual(HttpProbeOutcome.Completed, right.Outcome);
		Assert.AreEqual("pinned", right.Final.Response!.Body.Text);
		Assert.AreEqual(TlsCertificateProblems.None, right.Final.Tls!.Problems);
		Assert.AreEqual(1, server.Requests.Count, "Only the pinned request reached the server.");
	}

	[TestMethod]
	public async Task The_fingerprint_that_a_refused_server_shows_is_the_one_that_pins_it()
	{
		using X509Certificate2 own = TlsTestCertificates.CreateSelfSignedServer("self.test.local", ["self.test.local"]);

		await using HttpTestServer server = new(HttpTestReply.Ok("now it is known"), own);

		HttpProbeResult refused = await RunAsync(server, "https://app.test.local/", new HttpProbeOptions { ServerName = "self.test.local" });
		string shown = refused.Final.Tls!.Chain[0].FingerprintSha256;

		HttpProbeResult accepted = await RunAsync(server, "https://app.test.local/", new HttpProbeOptions { ServerName = "self.test.local", PinnedFingerprints = [shown] });

		Assert.AreEqual(HttpProbeOutcome.TlsFailed, refused.Outcome);
		Assert.AreEqual(HttpProbeOutcome.Completed, accepted.Outcome);
		Assert.AreEqual("now it is known", accepted.Final.Response!.Body.Text);
	}

	[TestMethod]
	public async Task When_only_a_pinned_certificate_is_accepted_a_trusted_one_that_is_not_pinned_is_not()
	{
		X509Certificate2 root = TlsTestCertificates.SharedAuthority();
		using X509Certificate2 leaf = TlsTestCertificates.CreateServer(root, "app.test.local", dnsNames: ["app.test.local"]);
		using X509Certificate2 other = TlsTestCertificates.CreateSelfSignedServer("other.test.local", ["other.test.local"]);

		await using HttpTestServer server = new(HttpTestReply.Ok("pinned"), leaf);

		HttpProbeOptions trusting = Trusting(root);

		HttpProbeResult notPinned = await RunAsync(server, "https://app.test.local/", trusting with { RequirePinned = true, PinnedFingerprints = [Fingerprint(other)] });
		HttpProbeResult pinned = await RunAsync(server, "https://app.test.local/", trusting with { RequirePinned = true, PinnedFingerprints = [Fingerprint(leaf)] });

		Assert.AreEqual(HttpProbeOutcome.TlsFailed, notPinned.Outcome);
		Assert.AreEqual(TlsCertificateProblems.NotPinned, notPinned.Final.Tls!.Problems);
		Assert.AreEqual(HttpProbeOutcome.Completed, pinned.Outcome);
	}

	// ---- the handshake itself -----------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task The_protocol_that_is_chosen_is_the_only_one_that_is_offered()
	{
		X509Certificate2 root = TlsTestCertificates.SharedAuthority();
		using X509Certificate2 leaf = TlsTestCertificates.CreateServer(root, "app.test.local", dnsNames: ["app.test.local"]);

		await using HttpTestServer server = new(HttpTestReply.Ok("1.2"), leaf, protocols: SslProtocols.Tls12);

		HttpProbeResult only12 = await RunAsync(server, "https://app.test.local/", Trusting(root) with { Protocols = TlsProtocolSelection.Tls12 });
		HttpProbeResult only13 = await RunAsync(server, "https://app.test.local/", Trusting(root) with { Protocols = TlsProtocolSelection.Tls13 });

		Assert.AreEqual(HttpProbeOutcome.Completed, only12.Outcome);
		Assert.AreEqual(TlsProtocolVersion.Tls12, only12.Final.Tls!.Protocol);
		Assert.AreEqual(HttpProbeOutcome.TlsFailed, only13.Outcome);
		Assert.AreEqual(1, server.Requests.Count);
	}

	[TestMethod]
	public async Task A_server_that_answers_a_tls_hello_with_text_is_a_failed_handshake()
	{
		using X509Certificate2 own = TlsTestCertificates.CreateSelfSignedServer("plain.test.local", ["plain.test.local"]);

		await using TlsTestServer server = new(own, behavior: TlsServerBehavior.PlainText);

		HttpProbeResult result = await new HttpProbe().ProbeAsync(Request($"https://127.0.0.1:{server.Port}/"), cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(HttpProbeOutcome.TlsFailed, result.Outcome);
		Assert.AreEqual(HttpPhase.Handshake, result.Final.Phase);
		Assert.IsFalse(string.IsNullOrWhiteSpace(result.Final.FailureDetail));
		Assert.IsFalse(result.Final.Tls!.Accepted);
		Assert.IsEmpty(result.Final.Tls.Chain);
		Assert.AreEqual(TlsCertificateProblems.NotPresented, result.Final.Tls.Problems);
	}

	[TestMethod]
	public async Task A_server_that_closes_the_connection_in_the_handshake_is_a_failed_handshake()
	{
		using X509Certificate2 own = TlsTestCertificates.CreateSelfSignedServer("closed.test.local", ["closed.test.local"]);

		await using TlsTestServer server = new(own, behavior: TlsServerBehavior.CloseAtOnce);

		HttpProbeResult result = await new HttpProbe().ProbeAsync(Request($"https://127.0.0.1:{server.Port}/"), cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(HttpProbeOutcome.TlsFailed, result.Outcome);
		Assert.AreEqual(HttpPhase.Handshake, result.Final.Phase);
	}

	[TestMethod]
	public async Task A_server_that_never_answers_the_hello_is_a_timeout_in_the_handshake()
	{
		using X509Certificate2 own = TlsTestCertificates.CreateSelfSignedServer("silent.test.local", ["silent.test.local"]);

		await using TlsTestServer server = new(own, behavior: TlsServerBehavior.Silent);

		HttpProbeResult result = await new HttpProbe().ProbeAsync(Request($"https://127.0.0.1:{server.Port}/"), new HttpProbeOptions { HandshakeTimeout = TimeSpan.FromMilliseconds(300) }, TestContext.CancellationToken);

		Assert.AreEqual(HttpProbeOutcome.TimedOut, result.Outcome);
		Assert.AreEqual(HttpPhase.Handshake, result.Final.Phase);
		Assert.AreEqual("The handshake did not complete in time.", result.Final.FailureDetail);
		Assert.IsFalse(result.Final.Tls!.Accepted);
		Assert.IsLessThan(TimeSpan.FromSeconds(10), result.Total);
	}

	[TestMethod]
	public async Task A_canceled_handshake_throws()
	{
		using X509Certificate2 own = TlsTestCertificates.CreateSelfSignedServer("silent.test.local", ["silent.test.local"]);

		await using TlsTestServer server = new(own, behavior: TlsServerBehavior.Silent);

		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
		Task<HttpProbeResult> probe = new HttpProbe().ProbeAsync(Request($"https://127.0.0.1:{server.Port}/"), cancellationToken: cancel.Token);

		Assert.IsTrue(await TestWait.UntilAsync(() => server.Accepted >= 1, TimeSpan.FromSeconds(10), TestContext.CancellationToken), "The connection never arrived.");

		await cancel.CancelAsync();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(async () => await probe);
	}

	// ---- redirects and tls --------------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task A_redirect_from_https_to_http_is_refused_and_nothing_is_sent_in_the_clear()
	{
		X509Certificate2 root = TlsTestCertificates.SharedAuthority();
		using X509Certificate2 leaf = TlsTestCertificates.CreateServer(root, "app.test.local", dnsNames: ["app.test.local"]);

		await using HttpTestServer secure = new(HttpTestReply.Status(302, "Found", string.Empty, "text/plain", "Location: http://app.test.local/clear"), leaf);
		await using HttpTestServer plain = new(HttpTestReply.Ok("must not be reached"));

		ScriptedConnector connector = new((endpoint, token) => HttpTestNetwork.ConnectAsync(endpoint.Port is 443 ? secure.Port : plain.Port, token));

		HttpProbeResult result = await new HttpProbe(HttpTestNetwork.Resolver(Hosts), connector, TimeProvider.System).ProbeAsync(Request("https://app.test.local/", Token), Trusting(root), TestContext.CancellationToken);

		Assert.AreEqual(HttpProbeOutcome.RedirectRefused, result.Outcome);
		Assert.HasCount(1, result.Hops);
		Assert.AreEqual(new HttpRedirect(HttpRedirectDecision.RefusedDowngrade, "http://app.test.local/clear"), result.Final.Redirect);
		Assert.AreEqual(0, plain.Accepted);
	}

	[TestMethod]
	public async Task A_redirect_from_http_to_https_is_followed_without_the_headers_that_identify_the_caller()
	{
		X509Certificate2 root = TlsTestCertificates.SharedAuthority();
		using X509Certificate2 leaf = TlsTestCertificates.CreateServer(root, "app.test.local", dnsNames: ["app.test.local"]);

		await using HttpTestServer plain = new(HttpTestReply.Status(301, "Moved Permanently", string.Empty, "text/plain", "Location: https://app.test.local/secure"));
		await using HttpTestServer secure = new(HttpTestReply.Ok("encrypted"), leaf);

		ScriptedConnector connector = new((endpoint, token) => HttpTestNetwork.ConnectAsync(endpoint.Port is 443 ? secure.Port : plain.Port, token));

		HttpProbeResult result = await new HttpProbe(HttpTestNetwork.Resolver(Hosts), connector, TimeProvider.System).ProbeAsync(
			Request("http://app.test.local/", [.. Token, new HttpHeader("Accept-Language", "cs")]),
			Trusting(root),
			TestContext.CancellationToken);

		Assert.AreEqual(HttpProbeOutcome.Completed, result.Outcome);
		Assert.HasCount(2, result.Hops);
		Assert.IsNull(result.Hops[0].Tls);
		Assert.IsTrue(result.Hops[1].Tls!.Accepted);
		Assert.AreEqual("Bearer secret-token", plain.Requests.Single().Header("Authorization"));
		Assert.IsNull(secure.Requests.Single().Header("Authorization"), "The scheme is part of the origin.");
		Assert.AreEqual("cs", secure.Requests.Single().Header("Accept-Language"));
		CollectionAssert.AreEqual(new[] { "Authorization" }, result.Hops[1].WithheldHeaders.ToArray());
		Assert.AreEqual("encrypted", result.Final.Response!.Body.Text);
	}

	[TestMethod]
	public async Task A_redirect_from_https_to_another_host_is_checked_for_that_host()
	{
		X509Certificate2 root = TlsTestCertificates.SharedAuthority();
		using X509Certificate2 leaf = TlsTestCertificates.CreateServer(root, "app.test.local", dnsNames: ["app.test.local"]);

		await using HttpTestServer one = new(HttpTestReply.Status(302, "Found", string.Empty, "text/plain", "Location: https://other.test.local/next"), leaf);
		await using HttpTestServer two = new(HttpTestReply.Ok("must not be reached"), leaf);

		int connections = 0;
		ScriptedConnector connector = new((_, token) => HttpTestNetwork.ConnectAsync(Interlocked.Increment(ref connections) is 1 ? one.Port : two.Port, token));

		HttpProbeResult result = await new HttpProbe(HttpTestNetwork.Resolver(Hosts), connector, TimeProvider.System).ProbeAsync(Request("https://app.test.local/", Token), Trusting(root), TestContext.CancellationToken);

		Assert.AreEqual(HttpProbeOutcome.TlsFailed, result.Outcome);
		Assert.HasCount(2, result.Hops);
		Assert.AreEqual(HttpRedirectDecision.Followed, result.Hops[0].Redirect!.Decision);
		Assert.AreEqual(TlsCertificateProblems.NameMismatch, result.Final.Tls!.Problems);
		await AssertNothingWasSentAsync(two);
	}

	[TestMethod]
	public async Task The_name_that_was_given_is_used_for_the_first_host_only()
	{
		X509Certificate2 root = TlsTestCertificates.SharedAuthority();
		using X509Certificate2 leaf = TlsTestCertificates.CreateServer(root, "app.test.local", dnsNames: ["app.test.local", "other.test.local"]);

		await using HttpTestServer server = new((_, index) => index is 0 ? HttpTestReply.Status(302, "Found", string.Empty, "text/plain", "Location: https://other.test.local/next") : HttpTestReply.Ok("there"), leaf);

		HttpProbeResult result = await RunAsync(server, "https://a.example/", Trusting(root) with { ServerName = "app.test.local" });

		Assert.AreEqual(HttpProbeOutcome.Completed, result.Outcome);
		Assert.HasCount(2, result.Hops);
		CollectionAssert.AreEqual(new[] { "app.test.local", "other.test.local" }, server.ServerNames.ToArray());
		Assert.AreEqual("a.example", server.Requests[0].Header("Host"), "The Host header is not changed by the name that the certificate is checked for.");
		Assert.AreEqual("other.test.local", server.Requests[1].Header("Host"));
	}

	[TestMethod]
	public async Task The_name_that_was_given_is_used_again_for_a_redirect_to_the_same_host_and_port()
	{
		X509Certificate2 root = TlsTestCertificates.SharedAuthority();
		using X509Certificate2 leaf = TlsTestCertificates.CreateServer(root, "app.test.local", dnsNames: ["app.test.local"]);

		await using HttpTestServer server = new((_, index) => index is 0 ? HttpTestReply.Status(302, "Found", string.Empty, "text/plain", "Location: /again") : HttpTestReply.Ok("there"), leaf);

		HttpProbeResult result = await RunAsync(server, "https://a.example/", Trusting(root) with { ServerName = "app.test.local" });

		Assert.AreEqual(HttpProbeOutcome.Completed, result.Outcome);
		CollectionAssert.AreEqual(new[] { "app.test.local", "app.test.local" }, server.ServerNames.ToArray());
	}
}
