// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Reflection;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using FilenQ.NetworkTools.Http;
using FilenQ.NetworkTools.Tls;

namespace FilenQ.NetworkTools.Tests;

/// <summary>
/// What is written down about a probe has no place for a secret. The tests put a recognizable value into every place that a person or a server could put one in (the address, a header of the request, its
/// body, the reason phrase of the answer, a header of the answer, its body, the address of a redirect, what a server said instead of HTTP) and look for it in the line that would be kept.
/// </summary>
[TestClass]
public sealed class HttpProbeLogTests
{
	private static readonly DateTimeOffset Moment = new(2026, 11, 24, 12, 0, 0, TimeSpan.Zero);

	private static readonly (string Host, string[] Addresses)[] Hosts =
	[
		("a.example", ["93.184.216.34"]),
		("b.example", ["93.184.216.35"]),
		("app.test.local", ["93.184.216.36"]),
	];

	/// <summary>Values that must never reach a kept line; each stands for what a caller or a server could have put in one place.</summary>
	private static readonly string[] Canaries =
	[
		"CanaryPathToken9f8e7d6c5b4a39",
		"9f8e7d6c5b4a39281706f5e4d3c2b1a0",
		"CANARY_QUERY",
		"CANARY_AUTH",
		"CANARY_COOKIE",
		"CANARY_KEY",
		"CANARY_BODY",
		"CANARY_REASON",
		"CANARY_SETCOOKIE",
		"CANARY_LOCATION",
		"CANARY_RESPONSE_BODY",
		"CANARY_ECHO",
	];

	public TestContext TestContext { get; set; } = null!;

	private static HttpProbeRequest Request(string url, string? method = null, IEnumerable<HttpHeader>? headers = null, string? body = null)
		=> HttpProbeRequest.Create(url, method, headers, body is null ? default : Encoding.UTF8.GetBytes(body));

	private Task<HttpProbeResult> ProbeAsync(HttpTestServer server, HttpProbeRequest request, HttpProbeOptions? options = null)
		=> new HttpProbe(HttpTestNetwork.Resolver(Hosts), HttpTestNetwork.ConnectorTo(server), TimeProvider.System).ProbeAsync(request, options, TestContext.CancellationToken);

	private static void AssertOneLineOfAscii(string line)
	{
		Assert.IsFalse(line.Contains('\n', StringComparison.Ordinal) || line.Contains('\r', StringComparison.Ordinal), "A line is a line.");
		Assert.IsTrue(line.All(static c => c is >= ' ' and < '\u007f'), "The line is ASCII, so that it is safe in every viewer.");
	}

	private static string[] Names(JsonElement array)
		=> [.. array.EnumerateArray().Select(static name => name.GetString()!)];

	// ---- the line that is kept -----------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task Nothing_that_a_caller_or_a_server_could_have_put_a_secret_in_reaches_the_line()
	{
		const string Body = """{"password":"CANARY_BODY"}""";

		await using HttpTestServer server = new((_, index) => index is 0
			? HttpTestReply.Status(303, "CANARY_REASON", "CANARY_RESPONSE_BODY_1", "text/plain", "Set-Cookie: sid=CANARY_SETCOOKIE", "Location: /cb?code=CANARY_LOCATION&state=1")
			: HttpTestReply.Ok("CANARY_RESPONSE_BODY_2", "X-Echo: CANARY_ECHO"));

		HttpProbeRequest request = Request(
			"http://a.example/hook/9f8e7d6c5b4a39281706f5e4d3c2b1a0/CanaryPathToken9f8e7d6c5b4a39?api_key=CANARY_QUERY&page=2",
			"POST",
			[new("Authorization", "Bearer CANARY_AUTH"), new("Cookie", "sid=CANARY_COOKIE"), new("X-Api-Key", "CANARY_KEY"), new("Content-Type", "application/json")],
			Body);

		HttpProbeResult result = await ProbeAsync(server, request);

		// The values are really in the result and on the wire, so that their absence from the line says something.
		Assert.AreEqual(HttpProbeOutcome.Completed, result.Outcome);
		Assert.AreEqual("CANARY_REASON", result.Hops[0].Response!.ReasonPhrase);
		Assert.AreEqual("CANARY_RESPONSE_BODY_1", result.Hops[0].Response!.Body.Text);
		Assert.AreEqual("CANARY_RESPONSE_BODY_2", result.Final.Response!.Body.Text);
		Assert.IsTrue(result.Hops[0].Response!.Headers.Any(static h => h.Value.Contains("CANARY_SETCOOKIE", StringComparison.Ordinal)));
		Assert.IsTrue(result.Final.Response!.Headers.Any(static h => h.Value.Contains("CANARY_ECHO", StringComparison.Ordinal)));
		Assert.IsTrue(result.Hops[0].Redirect!.Target!.Contains("CANARY_LOCATION", StringComparison.Ordinal));
		Assert.AreEqual("Bearer CANARY_AUTH", server.Requests[0].Header("Authorization"));
		Assert.AreEqual(Body, server.Requests[0].BodyText);

		string line = HttpProbeLogEntry.From(request, result, Moment).ToJsonLine();

		AssertOneLineOfAscii(line);

		foreach (string canary in Canaries)
			Assert.DoesNotContain(canary, line, StringComparison.OrdinalIgnoreCase, $"'{canary}' reached the line: {line}");
	}

	[TestMethod]
	public async Task The_line_says_what_happened_without_saying_what_was_said()
	{
		const string Body = """{"password":"CANARY_BODY"}""";

		await using HttpTestServer server = new((_, index) => index is 0
			? HttpTestReply.Status(303, "CANARY_REASON", "CANARY_RESPONSE_BODY_1", "text/plain", "Set-Cookie: sid=CANARY_SETCOOKIE", "Location: /cb?code=CANARY_LOCATION&state=1")
			: HttpTestReply.Ok("CANARY_RESPONSE_BODY_2", "X-Echo: CANARY_ECHO"));

		HttpProbeRequest request = Request(
			"http://a.example/hook/9f8e7d6c5b4a39281706f5e4d3c2b1a0?api_key=CANARY_QUERY&page=2#fragment",
			"POST",
			[new("Authorization", "Bearer CANARY_AUTH"), new("Cookie", "sid=CANARY_COOKIE"), new("X-Api-Key", "CANARY_KEY"), new("Content-Type", "application/json")],
			Body);

		HttpProbeResult result = await ProbeAsync(server, request);
		HttpProbeLogEntry entry = HttpProbeLogEntry.From(request, result, Moment);

		using JsonDocument document = JsonDocument.Parse(entry.ToJsonLine());

		JsonElement root = document.RootElement;

		Assert.AreEqual("2026-11-24T12:00:00+00:00", root.GetProperty("at").GetString());
		Assert.AreEqual("POST", root.GetProperty("method").GetString());
		Assert.AreEqual("http://a.example/hook/***?api_key=***&page=***", root.GetProperty("url").GetString());
		Assert.AreEqual("Completed", root.GetProperty("outcome").GetString());
		Assert.AreEqual(200, root.GetProperty("status").GetInt32());
		Assert.AreEqual(Encoding.UTF8.GetByteCount(Body), root.GetProperty("requestBodyBytes").GetInt32());
		CollectionAssert.AreEqual(new[] { "Authorization", "Cookie", "X-Api-Key", "Content-Type" }, Names(root.GetProperty("requestHeaderNames")));
		Assert.AreEqual(Math.Round(result.Total.TotalMilliseconds, 1, MidpointRounding.AwayFromZero), root.GetProperty("totalMilliseconds").GetDouble());

		JsonElement hops = root.GetProperty("hops");

		Assert.AreEqual(2, hops.GetArrayLength());

		JsonElement first = hops[0];

		Assert.AreEqual("POST", first.GetProperty("method").GetString());
		Assert.AreEqual("http://a.example/hook/***?api_key=***&page=***", first.GetProperty("url").GetString());
		Assert.AreEqual("Completed", first.GetProperty("outcome").GetString());
		Assert.AreEqual(303, first.GetProperty("status").GetInt32());
		Assert.AreEqual("Followed", first.GetProperty("redirect").GetString());
		Assert.AreEqual("http://a.example/cb?code=***&state=***", first.GetProperty("redirectTarget").GetString());
		Assert.AreEqual("93.184.216.34", first.GetProperty("address").GetString());
		Assert.AreEqual("CANARY_RESPONSE_BODY_1".Length, first.GetProperty("responseBodyBytes").GetInt32());
		CollectionAssert.AreEqual(result.Hops[0].Response!.Headers.Select(static h => h.Name).ToArray(), Names(first.GetProperty("responseHeaderNames")));
		Assert.Contains("Set-Cookie", Names(first.GetProperty("responseHeaderNames")));
		Assert.IsFalse(first.TryGetProperty("phase", out _), "A request that completed has no phase that it stopped in.");
		Assert.IsFalse(first.TryGetProperty("tlsProtocol", out _), "A request over http has no TLS.");
		Assert.IsFalse(first.TryGetProperty("certificateFingerprint", out _));

		JsonElement second = hops[1];

		Assert.AreEqual("GET", second.GetProperty("method").GetString());
		Assert.AreEqual("http://a.example/cb?code=***&state=***", second.GetProperty("url").GetString());
		Assert.AreEqual(200, second.GetProperty("status").GetInt32());
		Assert.IsFalse(second.TryGetProperty("redirect", out _));
		Assert.IsFalse(second.TryGetProperty("redirectTarget", out _));

		JsonElement timings = first.GetProperty("timings");

		CollectionAssert.AreEqual(
			new[] { "resolve", "connect", "handshake", "send", "firstByte", "download", "total" },
			timings.EnumerateObject().Select(static p => p.Name).ToArray());
		Assert.AreEqual(Math.Round(result.Hops[0].Timings.Total.TotalMilliseconds, 1, MidpointRounding.AwayFromZero), timings.GetProperty("total").GetDouble());
	}

	[TestMethod]
	public async Task What_a_server_says_that_is_not_http_is_not_quoted()
	{
		await using HttpTestServer server = new(HttpTestReply.Raw("SSH-2.0-CANARY_GREETING with CANARY_ECHO\r\n"));

		HttpProbeRequest request = Request("http://a.example/");
		HttpProbeResult result = await ProbeAsync(server, request);

		Assert.AreEqual(HttpProbeOutcome.ProtocolError, result.Outcome);
		Assert.IsTrue(result.Final.Received!.Contains("CANARY_GREETING", StringComparison.Ordinal), "The greeting is in the result, as it is meant to be.");

		string line = HttpProbeLogEntry.From(request, result, Moment).ToJsonLine();

		Assert.DoesNotContain("CANARY", line, StringComparison.OrdinalIgnoreCase);
		Assert.Contains("\"outcome\":\"ProtocolError\"", line, StringComparison.Ordinal);
		Assert.Contains("\"phase\":\"ResponseHeaders\"", line, StringComparison.Ordinal);
		Assert.DoesNotContain("\"status\"", line, StringComparison.Ordinal);
	}

	[TestMethod]
	[DataRow("ftp://user:CANARY_LOCATION@b.example/file", "RefusedScheme")]
	[DataRow("javascript:alert('CANARY_LOCATION')", "RefusedScheme")]
	[DataRow("http://user:CANARY_LOCATION@b.example/x", "RefusedLocation")]
	[DataRow("http://:CANARY_LOCATION@b.example/x", "RefusedLocation")]
	[DataRow("/p?token=CANARY_LOCATION", "Followed")]
	[DataRow("//b.example/p;jsessionid=CANARY_LOCATION", "Followed")]
	[DataRow("http://b.example/9f8e7d6c5b4a39281706f5e4d3c2b1a0/CANARY_LOCATION_TOKEN_AbC123", "Followed")]
	public async Task The_address_of_a_redirect_is_redacted_or_not_shown_at_all(string location, string decision)
	{
		await using HttpTestServer server = new((_, index) => index is 0 ? HttpTestReply.Redirect(302, location) : HttpTestReply.Ok("there"));

		HttpProbeRequest request = Request("http://a.example/");
		HttpProbeResult result = await ProbeAsync(server, request);

		Assert.AreEqual(decision, result.Hops[0].Redirect!.Decision.ToString());

		string line = HttpProbeLogEntry.From(request, result, Moment).ToJsonLine();

		Assert.DoesNotContain("CANARY_LOCATION", line, StringComparison.OrdinalIgnoreCase, line);
		Assert.DoesNotContain("9f8e7d6c5b4a39281706f5e4d3c2b1a0", line, StringComparison.Ordinal);
		Assert.Contains($"\"redirect\":\"{decision}\"", line, StringComparison.Ordinal);
	}

	[TestMethod]
	public async Task A_refused_redirect_has_no_address_and_a_followed_one_has_a_redacted_address()
	{
		await using HttpTestServer refusing = new(HttpTestReply.Redirect(302, "ftp://user:CANARY_LOCATION@b.example/file"));
		await using HttpTestServer following = new((_, index) => index is 0 ? HttpTestReply.Redirect(302, "/p?token=CANARY_LOCATION") : HttpTestReply.Ok("there"));

		HttpProbeRequest request = Request("http://a.example/");

		HttpProbeLogEntry refused = HttpProbeLogEntry.From(request, await ProbeAsync(refusing, request), Moment);
		HttpProbeLogEntry followed = HttpProbeLogEntry.From(request, await ProbeAsync(following, request), Moment);

		Assert.AreEqual(HttpProbeRedactor.NotShown, refused.Hops[0].RedirectTarget);
		Assert.AreEqual("http://a.example/p?token=***", followed.Hops[0].RedirectTarget);
	}

	// ---- failures ---------------------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task A_request_that_never_got_an_answer_has_its_phase_and_no_status()
	{
		HttpProbeRequest request = Request("http://nowhere.example/?q=CANARY_QUERY");
		HttpProbeResult result = await new HttpProbe(HttpTestNetwork.Resolver(), new ScriptedConnector((_, _) => throw new InvalidOperationException("never called")), TimeProvider.System).ProbeAsync(request, null, TestContext.CancellationToken);

		Assert.AreEqual(HttpProbeOutcome.ResolveFailed, result.Outcome);

		HttpProbeLogEntry entry = HttpProbeLogEntry.From(request, result, Moment);
		string line = entry.ToJsonLine();

		Assert.IsNull(entry.Status);
		Assert.AreEqual(HttpProbeOutcome.ResolveFailed, entry.Outcome);
		Assert.AreEqual(HttpPhase.Resolve, entry.Hops[0].Phase);
		Assert.IsNull(entry.Hops[0].Address);
		Assert.DoesNotContain("status", line, StringComparison.Ordinal);
		Assert.DoesNotContain("CANARY", line, StringComparison.Ordinal);
		Assert.Contains("\"url\":\"http://nowhere.example/?q=***\"", line, StringComparison.Ordinal);
		Assert.Contains("\"phase\":\"Resolve\"", line, StringComparison.Ordinal);
	}

	[TestMethod]
	public async Task The_certificate_that_a_server_presented_is_named_by_its_fingerprint_and_by_what_is_wrong_with_it()
	{
		using X509Certificate2 own = TlsTestCertificates.CreateSelfSignedServer("app.test.local", ["app.test.local"]);

		await using HttpTestServer server = new(HttpTestReply.Ok("must not be reached"), own);

		HttpProbeRequest request = Request("https://app.test.local/?token=CANARY_QUERY", headers: [new("Authorization", "Bearer CANARY_AUTH")]);
		HttpProbeResult result = await ProbeAsync(server, request);

		Assert.AreEqual(HttpProbeOutcome.TlsFailed, result.Outcome);

		HttpProbeLogEntry entry = HttpProbeLogEntry.From(request, result, Moment);
		HttpProbeLogHop hop = entry.Hops.Single();

		Assert.AreEqual(TlsCertificateFingerprint.Compute(own.RawData), hop.CertificateFingerprint);
		Assert.AreEqual("UnknownAuthority", hop.TlsProblems);
		Assert.IsNull(hop.TlsProtocol, "A handshake that did not complete has no protocol to name.");
		Assert.AreEqual(HttpPhase.Handshake, hop.Phase);
		Assert.DoesNotContain("CANARY", entry.ToJsonLine(), StringComparison.Ordinal);
	}

	[TestMethod]
	public async Task A_trusted_https_exchange_names_the_protocol_and_the_first_certificate()
	{
		X509Certificate2 root = TlsTestCertificates.SharedAuthority();
		using X509Certificate2 leaf = TlsTestCertificates.CreateServer(root, "app.test.local", dnsNames: ["app.test.local"]);

		await using HttpTestServer server = new(HttpTestReply.Ok("fine"), leaf);

		HttpProbeRequest request = Request("https://app.test.local/");
		HttpProbeResult result = await ProbeAsync(server, request, new HttpProbeOptions { RootCertificates = [TlsTestCertificates.PublicPart(root)] });

		Assert.AreEqual(HttpProbeOutcome.Completed, result.Outcome);

		HttpProbeLogHop hop = HttpProbeLogEntry.From(request, result, Moment).Hops.Single();

		Assert.AreEqual(result.Final.Tls!.Protocol.ToString(), hop.TlsProtocol);
		Assert.IsTrue(hop.TlsProtocol is "Tls12" or "Tls13", hop.TlsProtocol);
		Assert.AreEqual("None", hop.TlsProblems);
		Assert.AreEqual(TlsCertificateFingerprint.Compute(leaf.RawData), hop.CertificateFingerprint);
	}

	[TestMethod]
	public async Task The_certificate_that_is_kept_is_the_first_the_server_presented_when_it_presented_more_than_one()
	{
		X509Certificate2 root = TlsTestCertificates.SharedAuthority();
		using X509Certificate2 intermediate = TlsTestCertificates.CreateIntermediate(root, "FilenQ Log Intermediate");
		using X509Certificate2 leaf = TlsTestCertificates.CreateServer(intermediate, "app.test.local", dnsNames: ["app.test.local"]);

		await using HttpTestServer server = new(HttpTestReply.Ok("fine"), leaf, [intermediate]);

		HttpProbeRequest request = Request("https://app.test.local/");
		HttpProbeResult result = await ProbeAsync(server, request, new HttpProbeOptions { RootCertificates = [TlsTestCertificates.PublicPart(root)] });

		Assert.AreEqual(HttpProbeOutcome.Completed, result.Outcome);
		Assert.IsGreaterThanOrEqualTo(2, result.Final.Tls!.Chain.Count);

		HttpProbeLogHop hop = HttpProbeLogEntry.From(request, result, Moment).Hops.Single();

		Assert.AreEqual(TlsCertificateFingerprint.Compute(leaf.RawData), hop.CertificateFingerprint);
		Assert.AreNotEqual(TlsCertificateFingerprint.Compute(intermediate.RawData), hop.CertificateFingerprint);
	}

	[TestMethod]
	public void The_entry_tells_how_the_probe_ended_and_each_hop_tells_how_it_ended()
	{
		HttpProbeResult result = new(
			HttpProbeOutcome.ConnectFailed,
			[
				new HttpHop("http://a.example/start", "GET", HttpProbeOutcome.Completed),
				new HttpHop("http://b.example/next", "GET", HttpProbeOutcome.ConnectFailed),
			],
			TimeSpan.FromSeconds(1));

		HttpProbeLogEntry entry = HttpProbeLogEntry.From(Request("http://a.example/start"), result, Moment);

		Assert.AreEqual(HttpProbeOutcome.ConnectFailed, entry.Outcome);
		Assert.AreEqual(HttpProbeOutcome.Completed, entry.Hops[0].Outcome);
		Assert.AreEqual(HttpProbeOutcome.ConnectFailed, entry.Hops[1].Outcome);

		// A request that got no answer has no status and no body, and says so.
		Assert.IsNull(entry.Status);
		Assert.IsNull(entry.Hops[1].Status);
		Assert.AreEqual(0, entry.Hops[1].ResponseBodyBytes);
		Assert.IsEmpty(entry.Hops[1].ResponseHeaderNames);
	}

	[TestMethod]
	public void Every_part_of_the_time_of_a_request_is_kept_under_its_own_name_in_milliseconds()
	{
		HttpTimings timings = new(
			TimeSpan.FromMilliseconds(1),
			TimeSpan.FromMilliseconds(2),
			TimeSpan.FromMilliseconds(3),
			TimeSpan.FromMilliseconds(4),
			TimeSpan.FromMilliseconds(5),
			TimeSpan.FromMilliseconds(6),
			TimeSpan.FromMilliseconds(7));
		HttpProbeResult result = new(HttpProbeOutcome.Completed, [new HttpHop("http://a.example/", "GET", HttpProbeOutcome.Completed) { Timings = timings }], TimeSpan.FromMilliseconds(9));

		HttpProbeLogEntry entry = HttpProbeLogEntry.From(Request("http://a.example/"), result, Moment);
		HttpProbeLogTimings kept = entry.Hops[0].Timings;

		Assert.AreEqual(9.0, entry.TotalMilliseconds);
		CollectionAssert.AreEqual(
			new[] { 1.0, 2.0, 3.0, 4.0, 5.0, 6.0, 7.0 },
			new[] { kept.Resolve, kept.Connect, kept.Handshake, kept.Send, kept.FirstByte, kept.Download, kept.Total });
	}

	// ---- the entry ---------------------------------------------------------------------------------------------------------------------------------------------

	private static string TypeName(Type type)
		=> type.IsGenericType ? $"{type.Name[..type.Name.IndexOf('`', StringComparison.Ordinal)]}<{string.Join(",", type.GetGenericArguments().Select(TypeName))}>" : type.Name;

	private static string[] Fields(Type type)
		=> [.. type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(static p => p.Name != "EqualityContract").Select(static p => $"{p.Name}:{TypeName(p.PropertyType)}").Order(StringComparer.Ordinal)];

	/// <summary>
	/// A tripwire: a field that is added to what is kept must be added here too, which is the moment to ask whether a secret can be in it. There is no field for a header value, a body, a reason phrase, a
	/// failure text or what a server said.
	/// </summary>
	[TestMethod]
	public void The_entry_has_only_the_fields_that_were_chosen()
	{
		CollectionAssert.AreEqual(
			new[]
			{
				"At:DateTimeOffset", "Hops:IReadOnlyList<HttpProbeLogHop>", "Method:String", "Outcome:HttpProbeOutcome", "RequestBodyBytes:Int32", "RequestHeaderNames:IReadOnlyList<String>",
				"Status:Nullable<Int32>", "TotalMilliseconds:Double", "Url:String",
			},
			Fields(typeof(HttpProbeLogEntry)));

		CollectionAssert.AreEqual(
			new[]
			{
				"Address:String", "CertificateFingerprint:String", "Method:String", "Outcome:HttpProbeOutcome", "Phase:Nullable<HttpPhase>", "Redirect:Nullable<HttpRedirectDecision>",
				"RedirectTarget:String", "ResponseBodyBytes:Int32", "ResponseHeaderNames:IReadOnlyList<String>", "Status:Nullable<Int32>", "Timings:HttpProbeLogTimings",
				"TlsProblems:String", "TlsProtocol:String", "Url:String", "WithheldHeaders:IReadOnlyList<String>",
			},
			Fields(typeof(HttpProbeLogHop)));

		CollectionAssert.AreEqual(
			new[] { "Connect:Double", "Download:Double", "FirstByte:Double", "Handshake:Double", "Resolve:Double", "Send:Double", "Total:Double" },
			Fields(typeof(HttpProbeLogTimings)));
	}

	[TestMethod]
	public void Times_are_milliseconds_with_one_decimal_and_a_half_goes_away_from_zero()
	{
		HttpProbeResult result = new(
			HttpProbeOutcome.Completed,
			[
				new HttpHop("http://a.example/", "GET", HttpProbeOutcome.Completed)
				{
					Timings = new HttpTimings(TimeSpan.FromTicks(12_345), TimeSpan.FromTicks(500), TimeSpan.FromTicks(449), TimeSpan.FromTicks(450), TimeSpan.FromMilliseconds(1.25), TimeSpan.FromSeconds(2), TimeSpan.Zero),
				},
			],
			TimeSpan.FromTicks(15_000));

		HttpProbeLogEntry entry = HttpProbeLogEntry.From(Request("http://a.example/"), result, Moment);
		HttpProbeLogTimings timings = entry.Hops[0].Timings;

		Assert.AreEqual(1.5, entry.TotalMilliseconds);
		Assert.AreEqual(1.2, timings.Resolve);
		Assert.AreEqual(0.1, timings.Connect);
		Assert.AreEqual(0.0, timings.Handshake);
		Assert.AreEqual(0.0, timings.Send);
		Assert.AreEqual(1.3, timings.FirstByte);
		Assert.AreEqual(2000.0, timings.Download);
		Assert.AreEqual(0.0, timings.Total);
	}

	[TestMethod]
	public void A_probe_has_a_hop_for_every_request_but_the_entry_keeps_no_more_than_a_probe_can_make()
	{
		HttpHop hop = new("http://a.example/", "GET", HttpProbeOutcome.Completed);
		HttpProbeResult result = new(HttpProbeOutcome.TooManyRedirects, [.. Enumerable.Repeat(hop, 30)], TimeSpan.FromSeconds(1));

		HttpProbeLogEntry entry = HttpProbeLogEntry.From(Request("http://a.example/"), result, Moment);

		CollectionAssert.AreEqual(new[] { 21 }, new[] { HttpProbeLogEntry.MaxHops });
		Assert.HasCount(21, entry.Hops);
	}

	[TestMethod]
	public void The_address_is_written_as_ascii_whatever_the_caller_typed()
	{
		HttpProbeRequest request = Request("http://a.example/caf\u00e9/\u202e?x=\u00fc&\u2603=1", headers: [new("X-Name", "value")]);
		HttpProbeResult result = new(HttpProbeOutcome.Completed, [new HttpHop(request.Parsed.Text, "GET", HttpProbeOutcome.Completed)], TimeSpan.Zero);

		string line = HttpProbeLogEntry.From(request, result, Moment).ToJsonLine();

		AssertOneLineOfAscii(line);

		using JsonDocument document = JsonDocument.Parse(line);

		Assert.AreEqual("http://a.example/caf%C3%A9/%E2%80%AE?x=***&%E2%98%83=***", document.RootElement.GetProperty("url").GetString());
	}

	[TestMethod]
	public void The_address_of_a_hop_that_is_not_an_address_is_not_shown()
	{
		HttpProbeResult result = new(
			HttpProbeOutcome.Completed,
			[new HttpHop("https://user:CANARY_KEY@a.example/", "GET", HttpProbeOutcome.Completed) { Redirect = new HttpRedirect(HttpRedirectDecision.RefusedLocation, "http://u:CANARY_KEY@a.example/") }],
			TimeSpan.Zero);

		HttpProbeLogHop hop = HttpProbeLogEntry.From(Request("http://a.example/"), result, Moment).Hops[0];

		Assert.AreEqual(HttpProbeRedactor.NotShown, hop.Url);
		Assert.AreEqual(HttpProbeRedactor.NotShown, hop.RedirectTarget);
	}

	[TestMethod]
	public void Withheld_headers_are_named_and_an_address_is_a_text()
	{
		HttpProbeResult result = new(
			HttpProbeOutcome.Completed,
			[new HttpHop("http://a.example/", "GET", HttpProbeOutcome.Completed) { WithheldHeaders = ["Authorization", "Cookie"], Address = IPAddress.Parse("2001:db8::1") }],
			TimeSpan.Zero);

		HttpProbeLogHop hop = HttpProbeLogEntry.From(Request("http://a.example/"), result, Moment).Hops[0];

		CollectionAssert.AreEqual(new[] { "Authorization", "Cookie" }, hop.WithheldHeaders.ToArray());
		Assert.AreEqual("2001:db8::1", hop.Address);
	}

	[TestMethod]
	public void A_missing_request_or_result_is_an_error()
	{
		HttpProbeRequest request = Request("http://a.example/");
		HttpProbeResult result = new(HttpProbeOutcome.Completed, [new HttpHop("http://a.example/", "GET", HttpProbeOutcome.Completed)], TimeSpan.Zero);

		_ = Assert.Throws<ArgumentNullException>(() => HttpProbeLogEntry.From(null!, result, Moment));
		_ = Assert.Throws<ArgumentNullException>(() => HttpProbeLogEntry.From(request, null!, Moment));
	}
}
