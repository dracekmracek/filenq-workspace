// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Text;
using FilenQ.NetworkTools.Http;

namespace FilenQ.NetworkTools.Tests;

/// <summary>
/// Redirects are chosen by the server, so every rule about them is shown with a server that asks for them. The names resolve to addresses of the public ranges and every connection goes to the
/// server of the test on the loopback address, so that "the internet" and "this computer" can both be the subject of a test without leaving it.
/// </summary>
[TestClass]
public sealed class HttpRedirectTests
{
	private static readonly (string Host, string[] Addresses)[] Hosts =
	[
		("a.example", ["93.184.216.34"]),
		("b.example", ["93.184.216.35"]),
		("sub.a.example", ["93.184.216.36"]),
		("mixed.example", ["93.184.216.37", "10.0.0.7"]),
		("inside.example", ["192.168.1.10"]),
	];

	public TestContext TestContext { get; set; } = null!;

	private static HttpTestReply Redirecting(string location, int status = 302)
		=> HttpTestReply.Binary(Encoding.UTF8.GetBytes($"HTTP/1.1 {status} Found\r\nLocation: {location}\r\nContent-Length: 0\r\n\r\n"));

	private static HttpProbeRequest Request(string url, string? method = null, IEnumerable<HttpHeader>? headers = null, string? body = null)
		=> HttpProbeRequest.Create(url, method, headers, body is null ? default : Encoding.UTF8.GetBytes(body));

	private Task<HttpProbeResult> RunAsync(HttpTestServer server, string url, string? method = null, IEnumerable<HttpHeader>? headers = null, string? body = null, HttpProbeOptions? options = null, ScriptedConnector? connector = null)
		=> new HttpProbe(HttpTestNetwork.Resolver(Hosts), connector ?? HttpTestNetwork.ConnectorTo(server), TimeProvider.System).ProbeAsync(Request(url, method, headers, body), options, TestContext.CancellationToken);

	// ---- following --------------------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task A_redirect_is_followed_to_the_address_the_server_names_and_every_request_is_a_hop()
	{
		await using HttpTestServer server = new((request, _) => request.Target switch
		{
			"/start" => HttpTestReply.Status(302, "Found", "moved", "text/plain", "Location: /next?x=1"),
			"/next?x=1" => HttpTestReply.Ok("arrived"),
			_ => HttpTestReply.Status(500, "Unexpected"),
		});

		HttpProbeResult result = await RunAsync(server, "http://a.example/start#fragment");

		Assert.AreEqual(HttpProbeOutcome.Completed, result.Outcome);
		Assert.HasCount(2, result.Hops);
		Assert.AreEqual("http://a.example/start", result.Hops[0].Url);
		Assert.AreEqual(302, result.Hops[0].Response!.StatusCode);
		Assert.AreEqual("moved", result.Hops[0].Response!.Body.Text);
		Assert.AreEqual(new HttpRedirect(HttpRedirectDecision.Followed, "http://a.example/next?x=1"), result.Hops[0].Redirect);
		Assert.AreEqual("http://a.example/next?x=1", result.Hops[1].Url);
		Assert.IsNull(result.Hops[1].Redirect);
		Assert.AreEqual("arrived", result.Final.Response!.Body.Text);
		Assert.AreEqual(2, server.Accepted, "Every request has a connection of its own.");
		CollectionAssert.AreEqual(new[] { "/start", "/next?x=1" }, server.Requests.Select(static r => r.Target).ToArray());
	}

	[TestMethod]
	[DataRow(301)]
	[DataRow(302)]
	[DataRow(303)]
	[DataRow(307)]
	[DataRow(308)]
	public async Task The_five_statuses_that_redirect_are_followed(int status)
	{
		await using HttpTestServer server = new((_, index) => index is 0 ? Redirecting("/next", status) : HttpTestReply.Ok("there"));

		HttpProbeResult result = await RunAsync(server, "http://a.example/");

		Assert.HasCount(2, result.Hops);
		Assert.AreEqual(HttpRedirectDecision.Followed, result.Hops[0].Redirect!.Decision);
		Assert.AreEqual("there", result.Final.Response!.Body.Text);
	}

	[TestMethod]
	[DataRow(200)]
	[DataRow(201)]
	[DataRow(300)]
	[DataRow(304)]
	[DataRow(305)]
	[DataRow(306)]
	[DataRow(404)]
	[DataRow(500)]
	public async Task The_other_statuses_are_not_followed_even_when_they_name_a_location(int status)
	{
		await using HttpTestServer server = new(HttpTestReply.Status(status, "Whatever", string.Empty, "text/plain", "Location: /next"));

		HttpProbeResult result = await RunAsync(server, "http://a.example/");

		Assert.AreEqual(HttpProbeOutcome.Completed, result.Outcome);
		Assert.HasCount(1, result.Hops);
		Assert.IsNull(result.Final.Redirect);
		Assert.AreEqual(1, server.Accepted);
	}

	[TestMethod]
	public async Task A_redirect_whose_answer_did_not_come_whole_is_not_followed()
	{
		await using HttpTestServer server = new(HttpTestReply.Raw("HTTP/1.1 302 Found\r\nLocation: /next\r\nContent-Length: 10\r\n\r\nabc"));

		HttpProbeResult result = await RunAsync(server, "http://a.example/");

		Assert.AreEqual(HttpProbeOutcome.ConnectionLost, result.Outcome);
		Assert.HasCount(1, result.Hops);
		Assert.IsNull(result.Final.Redirect);
		Assert.AreEqual(1, server.Accepted);
	}

	// ---- the method and the body of the next request ------------------------------------------------------------------------------------------------------------

	[TestMethod]
	[DataRow("content-type")]
	[DataRow("CONTENT-TYPE")]
	[DataRow("Content-type")]
	public async Task A_content_type_is_dropped_with_the_body_whatever_the_case_of_its_name(string name)
	{
		await using HttpTestServer server = new((_, index) => index is 0 ? Redirecting("/next", 303) : HttpTestReply.Ok());

		_ = await RunAsync(server, "http://a.example/", "POST", [new HttpHeader(name, "text/plain")], "payload");

		Assert.HasCount(2, server.Requests);
		Assert.AreEqual("GET", server.Requests[1].Method);
		Assert.IsNull(server.Requests[1].Header("Content-Type"));
	}

	[TestMethod]
	[DataRow("POST", 301, "GET", false)]
	[DataRow("POST", 302, "GET", false)]
	[DataRow("POST", 303, "GET", false)]
	[DataRow("POST", 307, "POST", true)]
	[DataRow("POST", 308, "POST", true)]
	[DataRow("PUT", 301, "PUT", true)]
	[DataRow("PUT", 302, "PUT", true)]
	[DataRow("PUT", 303, "GET", false)]
	[DataRow("PUT", 307, "PUT", true)]
	[DataRow("PUT", 308, "PUT", true)]
	[DataRow("PATCH", 302, "PATCH", true)]
	[DataRow("PATCH", 303, "GET", false)]
	[DataRow("DELETE", 301, "DELETE", true)]
	[DataRow("DELETE", 303, "GET", false)]
	[DataRow("GET", 301, "GET", true)]
	[DataRow("GET", 303, "GET", true)]
	[DataRow("GET", 307, "GET", true)]
	[DataRow("HEAD", 301, "HEAD", true)]
	[DataRow("HEAD", 303, "HEAD", true)]
	[DataRow("HEAD", 308, "HEAD", true)]
	[DataRow("OPTIONS", 302, "OPTIONS", true)]
	[DataRow("OPTIONS", 303, "GET", false)]
	public async Task The_method_and_the_body_of_the_next_request_follow_the_status(string method, int status, string expectedMethod, bool bodyKept)
	{
		await using HttpTestServer server = new((_, index) => index is 0 ? Redirecting("/next", status) : HttpTestReply.Ok());

		bool hasBody = method is "POST" or "PUT" or "PATCH" or "DELETE";

		HttpProbeResult result = await RunAsync(server, "http://a.example/", method, hasBody ? [new HttpHeader("Content-Type", "text/plain")] : null, hasBody ? "payload" : null);

		Assert.HasCount(2, result.Hops);

		HttpTestRequest first = server.Requests[0];
		HttpTestRequest second = server.Requests[1];

		Assert.AreEqual(method, first.Method);
		Assert.AreEqual(expectedMethod, second.Method);
		Assert.AreEqual(expectedMethod, result.Hops[1].Method);

		bool carriesBody = hasBody && bodyKept;

		Assert.AreEqual(carriesBody ? "payload" : string.Empty, second.BodyText);
		Assert.AreEqual(carriesBody ? "text/plain" : null, second.Header("Content-Type"));
		Assert.AreEqual(carriesBody ? "7" : null, second.Header("Content-Length"));
	}

	[TestMethod]
	public async Task A_post_that_is_turned_into_a_get_may_be_redirected_again_to_the_address_it_began_with()
	{
		await using HttpTestServer server = new((request, index) => index switch
		{
			0 => Redirecting("/a"),
			_ => HttpTestReply.Ok($"{request.Method} {request.Target}"),
		});

		HttpProbeResult result = await RunAsync(server, "http://a.example/a", "POST", body: "x");

		Assert.AreEqual(HttpProbeOutcome.Completed, result.Outcome, "POST /a and GET /a are not the same request.");
		Assert.AreEqual("GET /a", result.Final.Response!.Body.Text);
	}

	// ---- where the next request goes ----------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	[DataRow("/abs", "http://a.example/abs", "/abs")]
	[DataRow("rel", "http://a.example/dir/rel", "/dir/rel")]
	[DataRow("../up", "http://a.example/up", "/up")]
	[DataRow("?other=2", "http://a.example/dir/page?other=2", "/dir/page?other=2")]
	[DataRow("//b.example/x", "http://b.example/x", "/x")]
	[DataRow("http://b.example:8080/y?z=1#frag", "http://b.example:8080/y?z=1", "/y?z=1")]
	[DataRow("HTTP://B.EXAMPLE/Z", "http://b.example/Z", "/Z")]
	[DataRow("  /padded  ", "http://a.example/padded", "/padded")]
	[DataRow("/caf\u00e9", "http://a.example/caf%C3%A9", "/caf%C3%A9")]
	[DataRow("/a b", "http://a.example/a%20b", "/a%20b")]
	public async Task A_location_is_resolved_against_the_address_that_was_requested(string location, string expectedUrl, string expectedTarget)
	{
		await using HttpTestServer server = new((_, index) => index is 0 ? Redirecting(location) : HttpTestReply.Ok());

		HttpProbeResult result = await RunAsync(server, "http://a.example/dir/page?q=1");

		Assert.HasCount(2, result.Hops);
		Assert.AreEqual(new HttpRedirect(HttpRedirectDecision.Followed, expectedUrl), result.Hops[0].Redirect);
		Assert.AreEqual(expectedUrl, result.Hops[1].Url);
		Assert.AreEqual(expectedTarget, server.Requests[1].Target);
	}

	[TestMethod]
	public async Task A_redirect_to_another_host_asks_that_host_by_its_name_and_connects_to_its_address()
	{
		await using HttpTestServer server = new((_, index) => index is 0 ? Redirecting("http://b.example:8080/other") : HttpTestReply.Ok());
		ScriptedConnector connector = HttpTestNetwork.ConnectorTo(server);

		HttpProbeResult result = await RunAsync(server, "http://a.example/", connector: connector);

		Assert.AreEqual("a.example", server.Requests[0].Header("Host"));
		Assert.AreEqual("b.example:8080", server.Requests[1].Header("Host"));
		Assert.AreEqual(IPAddress.Parse("93.184.216.34"), result.Hops[0].Address);
		Assert.AreEqual(IPAddress.Parse("93.184.216.35"), result.Hops[1].Address);
		CollectionAssert.AreEqual(new[] { "93.184.216.34:80", "93.184.216.35:8080" }, connector.Endpoints.Select(static e => e.ToString()).ToArray());
	}

	// ---- what is kept and what is withheld ----------------------------------------------------------------------------------------------------------------------

	private static readonly HttpHeader[] Identifying =
	[
		new("Authorization", "Bearer secret"),
		new("Cookie", "session=abc"),
		new("X-Api-Key", "key"),
		new("Accept-Language", "cs"),
		new("Cache-Control", "no-cache"),
	];

	[TestMethod]
	[DataRow("/p", false)]
	[DataRow("http://a.example:80/p", false)]
	[DataRow("http://A.EXAMPLE/p", false)]
	[DataRow("http://a.example:8080/p", true)]
	[DataRow("http://b.example/p", true)]
	[DataRow("http://sub.a.example/p", true)]
	public async Task The_headers_that_identify_the_caller_go_to_the_same_origin_and_not_to_another(string location, bool otherOrigin)
	{
		await using HttpTestServer server = new((_, index) => index is 0 ? Redirecting(location) : HttpTestReply.Ok());

		HttpProbeResult result = await RunAsync(server, "http://a.example/start", headers: Identifying);

		Assert.HasCount(2, result.Hops);
		Assert.IsEmpty(result.Hops[0].WithheldHeaders);

		HttpTestRequest second = server.Requests[1];

		Assert.AreEqual("cs", second.Header("Accept-Language"));
		Assert.AreEqual("no-cache", second.Header("Cache-Control"));
		Assert.AreEqual("FilenQ-Probe/1", second.Header("User-Agent"));

		if (otherOrigin)
		{
			CollectionAssert.AreEqual(new[] { "Authorization", "Cookie", "X-Api-Key" }, result.Hops[1].WithheldHeaders.ToArray());
			Assert.IsNull(second.Header("Authorization"));
			Assert.IsNull(second.Header("Cookie"));
			Assert.IsNull(second.Header("X-Api-Key"));
		}
		else
		{
			Assert.IsEmpty(result.Hops[1].WithheldHeaders);
			Assert.AreEqual("Bearer secret", second.Header("Authorization"));
			Assert.AreEqual("session=abc", second.Header("Cookie"));
			Assert.AreEqual("key", second.Header("X-Api-Key"));
		}
	}

	[TestMethod]
	public async Task What_was_withheld_is_not_given_back_when_a_redirect_returns_to_the_first_origin()
	{
		await using HttpTestServer server = new((_, index) => index switch
		{
			0 => Redirecting("http://b.example/away"),
			1 => Redirecting("http://a.example/home"),
			_ => HttpTestReply.Ok(),
		});

		HttpProbeResult result = await RunAsync(server, "http://a.example/start", headers: Identifying);

		Assert.HasCount(3, result.Hops);
		Assert.AreEqual("Bearer secret", server.Requests[0].Header("Authorization"));
		Assert.IsNull(server.Requests[1].Header("Authorization"));
		Assert.IsNull(server.Requests[2].Header("Authorization"), "A server on another origin could have changed the address that the last redirect names.");
		Assert.IsEmpty(result.Hops[2].WithheldHeaders);
	}

	// ---- what is refused ----------------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task A_redirect_without_a_location_is_refused_and_the_answer_is_shown()
	{
		await using HttpTestServer server = new(HttpTestReply.Status(302, "Found", "no place to go"));

		HttpProbeResult result = await RunAsync(server, "http://a.example/");

		Assert.AreEqual(HttpProbeOutcome.RedirectRefused, result.Outcome);
		Assert.HasCount(1, result.Hops);
		Assert.AreEqual(HttpProbeOutcome.Completed, result.Final.Outcome);
		Assert.AreEqual(new HttpRedirect(HttpRedirectDecision.RefusedLocation, null), result.Final.Redirect);
		Assert.AreEqual("no place to go", result.Final.Response!.Body.Text);
	}

	[TestMethod]
	[DataRow("location: /next")]
	[DataRow("LOCATION: /next")]
	[DataRow("LoCaTiOn: /next")]
	public async Task The_name_of_the_location_header_is_read_whatever_its_case_is(string header)
	{
		await using HttpTestServer server = new((_, index) => index is 0 ? HttpTestReply.Status(302, "Found", string.Empty, "text/plain", header) : HttpTestReply.Ok("there"));

		HttpProbeResult result = await RunAsync(server, "http://a.example/");

		Assert.AreEqual(HttpProbeOutcome.Completed, result.Outcome);
		Assert.HasCount(2, result.Hops);
		Assert.AreEqual("http://a.example/next", result.Hops[1].Url);
	}

	[TestMethod]
	[DataRow("Location-Hint: /other")]
	[DataRow("Locations: /other")]
	[DataRow("X-Location: /other")]
	[DataRow("Content-Location: /other")]
	public async Task A_header_whose_name_only_contains_location_is_not_a_second_place_to_go_to(string other)
	{
		await using HttpTestServer server = new((_, index) => index is 0 ? HttpTestReply.Status(302, "Found", string.Empty, "text/plain", "Location: /next", other) : HttpTestReply.Ok("there"));

		HttpProbeResult result = await RunAsync(server, "http://a.example/");

		Assert.AreEqual(HttpProbeOutcome.Completed, result.Outcome, "Only the header that is called Location says where to go.");
		Assert.AreEqual("http://a.example/next", result.Hops[1].Url);
	}

	[TestMethod]
	public async Task A_header_that_is_not_called_location_does_not_say_where_to_go()
	{
		await using HttpTestServer server = new(HttpTestReply.Status(302, "Found", "elsewhere", "text/plain", "Location-Hint: /other", "Content-Location: /other"));

		HttpProbeResult result = await RunAsync(server, "http://a.example/");

		Assert.AreEqual(HttpProbeOutcome.RedirectRefused, result.Outcome);
		Assert.AreEqual(new HttpRedirect(HttpRedirectDecision.RefusedLocation, null), result.Final.Redirect);
		Assert.AreEqual(1, server.Accepted);
	}

	[TestMethod]
	public async Task Two_locations_are_refused_because_the_probe_does_not_choose_between_them()
	{
		await using HttpTestServer server = new(HttpTestReply.Status(302, "Found", string.Empty, "text/plain", "Location: /one", "Location: /two"));

		HttpProbeResult result = await RunAsync(server, "http://a.example/");

		Assert.AreEqual(HttpProbeOutcome.RedirectRefused, result.Outcome);
		Assert.AreEqual(new HttpRedirect(HttpRedirectDecision.RefusedLocation, null), result.Final.Redirect);
		Assert.AreEqual(1, server.Accepted);
	}

	[TestMethod]
	[DataRow("")]
	[DataRow("   ")]
	[DataRow("http://")]
	[DataRow("http://user:secret@b.example/")]
	[DataRow("http://:secret@b.example/")]
	[DataRow("http://b.example:99999/")]
	[DataRow("http://b.example:0/")]
	[DataRow("http://[::1/")]
	[DataRow("http://::1/")]
	[DataRow("http://127.1/")]
	[DataRow("http://b.example\\@c.example/")]
	public async Task A_location_that_is_not_an_address_is_refused_and_is_never_shown_when_it_has_a_password(string location)
	{
		await using HttpTestServer server = new(Redirecting(location));

		HttpProbeResult result = await RunAsync(server, "http://a.example/");

		Assert.AreEqual(HttpProbeOutcome.RedirectRefused, result.Outcome);
		Assert.AreEqual(new HttpRedirect(HttpRedirectDecision.RefusedLocation, null), result.Final.Redirect);
		Assert.AreEqual(1, server.Accepted);
	}

	[TestMethod]
	[DataRow("abc", true)]
	[DataRow("abcd", false)]
	public async Task The_address_that_a_location_names_may_be_8192_characters_once_it_is_encoded_and_not_one_more(string tail, bool followed)
	{
		// "http://a.example" is 16 characters and a space is three as %20: 16 + 1 + 2724 * 3 + 3 is 8192.
		await using HttpTestServer server = new((_, index) => index is 0 ? Redirecting("/" + new string(' ', 2724) + tail) : HttpTestReply.Ok());

		HttpProbeResult result = await RunAsync(server, "http://a.example/");

		Assert.AreEqual(followed ? HttpProbeOutcome.Completed : HttpProbeOutcome.RedirectRefused, result.Outcome);
		Assert.AreEqual(followed ? HttpRedirectDecision.Followed : HttpRedirectDecision.RefusedLocation, result.Hops[0].Redirect!.Decision);
		Assert.AreEqual(followed ? 2 : 1, result.Hops.Count);
	}

	[TestMethod]
	[DataRow("ftp://b.example/file", "ftp://b.example/file")]
	[DataRow("file:///etc/passwd", "file:///etc/passwd")]
	[DataRow("javascript:alert(1)", "javascript:alert(1)")]
	[DataRow("data:text/html,x", "data:text/html,x")]
	[DataRow("ws://b.example/", "ws://b.example/")]
	[DataRow("  gopher://b.example/  ", "gopher://b.example/")]
	[DataRow("\u00a0gopher://b.example/\u00a0", "gopher://b.example/")]
	[DataRow("\u3000ftp://b.example/\u2003", "ftp://b.example/")]
	public async Task A_scheme_other_than_http_and_https_is_refused_and_named(string location, string shown)
	{
		await using HttpTestServer server = new(Redirecting(location));

		HttpProbeResult result = await RunAsync(server, "http://a.example/");

		Assert.AreEqual(HttpProbeOutcome.RedirectRefused, result.Outcome);
		Assert.AreEqual(new HttpRedirect(HttpRedirectDecision.RefusedScheme, shown), result.Final.Redirect);
		Assert.AreEqual(1, server.Accepted);
	}

	[TestMethod]
	public async Task The_address_of_a_refused_scheme_is_made_safe_before_it_is_shown()
	{
		await using HttpTestServer server = new(Redirecting("javascript:\u202ealert(1)\u001b[2J"));

		HttpProbeResult result = await RunAsync(server, "http://a.example/");

		Assert.AreEqual(HttpRedirectDecision.RefusedScheme, result.Final.Redirect!.Decision);
		Assert.AreEqual("javascript:?alert(1)?[2J", result.Final.Redirect.Target);
	}

	[TestMethod]
	public async Task A_redirect_to_the_same_address_is_a_loop()
	{
		await using HttpTestServer server = new(Redirecting("/loop"));

		HttpProbeResult result = await RunAsync(server, "http://a.example/loop");

		Assert.AreEqual(HttpProbeOutcome.RedirectRefused, result.Outcome);
		Assert.HasCount(1, result.Hops);
		Assert.AreEqual(new HttpRedirect(HttpRedirectDecision.RefusedLoop, "http://a.example/loop"), result.Final.Redirect);
		Assert.AreEqual(1, server.Accepted);
	}

	[TestMethod]
	[DataRow("http://A.example:80/loop")]
	[DataRow("/loop#again")]
	[DataRow("http://a.example./loop")]
	public async Task The_same_address_is_the_same_whichever_way_it_is_written(string location)
	{
		await using HttpTestServer server = new(Redirecting(location));

		HttpProbeResult result = await RunAsync(server, "http://a.example/loop");

		Assert.AreEqual(HttpRedirectDecision.RefusedLoop, result.Final.Redirect!.Decision);
	}

	[TestMethod]
	public async Task A_loop_through_several_addresses_is_found_when_the_first_one_comes_again()
	{
		await using HttpTestServer server = new((request, _) => request.Target switch
		{
			"/a" => Redirecting("/b"),
			"/b" => Redirecting("/c"),
			_ => Redirecting("/a"),
		});

		HttpProbeResult result = await RunAsync(server, "http://a.example/a");

		Assert.AreEqual(HttpProbeOutcome.RedirectRefused, result.Outcome);
		Assert.HasCount(3, result.Hops);
		Assert.AreEqual(new HttpRedirect(HttpRedirectDecision.RefusedLoop, "http://a.example/a"), result.Final.Redirect);
		Assert.AreEqual(3, server.Accepted);
	}

	[TestMethod]
	public async Task A_loop_that_never_comes_back_to_the_first_address_is_found_as_well()
	{
		await using HttpTestServer server = new((request, _) => request.Target switch
		{
			"/a" => Redirecting("/b"),
			"/b" => Redirecting("/c"),
			_ => Redirecting("/b"),
		});

		HttpProbeResult result = await RunAsync(server, "http://a.example/a");

		Assert.AreEqual(HttpProbeOutcome.RedirectRefused, result.Outcome);
		Assert.HasCount(3, result.Hops);
		Assert.AreEqual(new HttpRedirect(HttpRedirectDecision.RefusedLoop, "http://a.example/b"), result.Final.Redirect);
		Assert.AreEqual(3, server.Accepted);
	}

	// ---- how many -----------------------------------------------------------------------------------------------------------------------------------------------

	private static HttpTestServer Chain(int length)
		=> new((request, _) => int.Parse(request.Target.AsSpan(1), System.Globalization.CultureInfo.InvariantCulture) < length ? Redirecting($"/{int.Parse(request.Target.AsSpan(1), System.Globalization.CultureInfo.InvariantCulture) + 1}") : HttpTestReply.Ok("end"));

	[TestMethod]
	public async Task A_chain_that_is_exactly_as_long_as_allowed_is_followed_to_its_end()
	{
		await using HttpTestServer server = Chain(3);

		HttpProbeResult result = await RunAsync(server, "http://a.example/0", options: new HttpProbeOptions { MaxRedirects = 3 });

		Assert.AreEqual(HttpProbeOutcome.Completed, result.Outcome);
		Assert.HasCount(4, result.Hops);
		Assert.AreEqual("end", result.Final.Response!.Body.Text);
	}

	[TestMethod]
	public async Task A_chain_that_is_one_longer_stops_with_the_last_answer_and_the_address_that_was_not_requested()
	{
		await using HttpTestServer server = Chain(4);

		HttpProbeResult result = await RunAsync(server, "http://a.example/0", options: new HttpProbeOptions { MaxRedirects = 3 });

		Assert.AreEqual(HttpProbeOutcome.TooManyRedirects, result.Outcome);
		Assert.HasCount(4, result.Hops);
		Assert.AreEqual(new HttpRedirect(HttpRedirectDecision.TooMany, "http://a.example/4"), result.Final.Redirect);
		Assert.AreEqual(HttpProbeOutcome.Completed, result.Final.Outcome);
		Assert.AreEqual(302, result.Final.Response!.StatusCode);
		Assert.AreEqual(4, server.Accepted);
	}

	[TestMethod]
	public async Task By_default_five_redirects_are_followed_and_a_sixth_is_not()
	{
		await using HttpTestServer five = Chain(5);
		await using HttpTestServer six = Chain(6);

		HttpProbeResult followed = await RunAsync(five, "http://a.example/0");
		HttpProbeResult stopped = await RunAsync(six, "http://a.example/0");

		Assert.AreEqual(HttpProbeOutcome.Completed, followed.Outcome);
		Assert.HasCount(6, followed.Hops);
		Assert.AreEqual(HttpProbeOutcome.TooManyRedirects, stopped.Outcome);
		Assert.HasCount(6, stopped.Hops);
	}

	[TestMethod]
	public async Task The_limit_of_twenty_is_allowed()
	{
		await using HttpTestServer server = Chain(20);

		HttpProbeResult result = await RunAsync(server, "http://a.example/0", options: new HttpProbeOptions { MaxRedirects = 20 });

		Assert.AreEqual(HttpProbeOutcome.Completed, result.Outcome);
		Assert.HasCount(21, result.Hops);
	}

	[TestMethod]
	public async Task With_no_redirects_allowed_the_first_answer_is_the_result_and_says_where_it_pointed()
	{
		await using HttpTestServer server = new(Redirecting("/next"));

		HttpProbeResult result = await RunAsync(server, "http://a.example/", options: new HttpProbeOptions { MaxRedirects = 0 });

		Assert.AreEqual(HttpProbeOutcome.Completed, result.Outcome);
		Assert.HasCount(1, result.Hops);
		Assert.AreEqual(new HttpRedirect(HttpRedirectDecision.NotFollowed, "http://a.example/next"), result.Final.Redirect);
		Assert.AreEqual(1, server.Accepted);
	}

	[TestMethod]
	public async Task With_no_redirects_allowed_a_location_that_is_not_an_address_is_not_shown_as_one()
	{
		await using HttpTestServer server = new(Redirecting("http://user:pw@b.example/"));

		HttpProbeResult result = await RunAsync(server, "http://a.example/", options: new HttpProbeOptions { MaxRedirects = 0 });

		Assert.AreEqual(new HttpRedirect(HttpRedirectDecision.NotFollowed, null), result.Final.Redirect);
	}

	// ---- this computer and its network --------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	[DataRow("http://127.0.0.1/inner")]
	[DataRow("http://127.255.255.254/inner")]
	[DataRow("http://10.0.0.1/inner")]
	[DataRow("http://172.16.0.1/inner")]
	[DataRow("http://172.31.255.255/inner")]
	[DataRow("http://192.168.0.1/inner")]
	[DataRow("http://169.254.169.254/inner")]
	[DataRow("http://100.64.0.1/inner")]
	[DataRow("http://0.0.0.0/inner")]
	[DataRow("http://[::1]/inner")]
	[DataRow("http://[fd00::1]/inner")]
	[DataRow("http://[fe80::1]/inner")]
	[DataRow("http://[::ffff:10.0.0.1]/inner")]
	[DataRow("http://[::ffff:127.0.0.1]/inner")]
	[DataRow("http://inside.example/inner")]
	[DataRow("http://mixed.example/inner")]
	public async Task A_redirect_from_the_internet_to_this_computer_or_its_network_is_refused_and_nothing_is_connected(string location)
	{
		await using HttpTestServer server = new(Redirecting(location));
		ScriptedConnector connector = HttpTestNetwork.ConnectorTo(server);

		HttpProbeResult result = await RunAsync(server, "http://a.example/", connector: connector);

		Assert.AreEqual(HttpProbeOutcome.RedirectRefused, result.Outcome);
		Assert.HasCount(1, result.Hops);
		Assert.AreEqual(HttpRedirectDecision.RefusedLocalNetwork, result.Final.Redirect!.Decision);
		Assert.AreEqual(location, result.Final.Redirect.Target);
		Assert.AreEqual(1, server.Accepted);
		CollectionAssert.AreEqual(new[] { "93.184.216.34:80" }, connector.Endpoints.Select(static e => e.ToString()).ToArray());
	}

	[TestMethod]
	public async Task The_address_of_a_redirect_to_the_local_network_is_cut_to_the_length_of_a_shown_address()
	{
		string location = "http://inside.example/" + new string('a', HttpProbe.MaxTargetLength + 100);
		await using HttpTestServer server = new(Redirecting(location));

		HttpProbeResult result = await RunAsync(server, "http://a.example/");

		Assert.AreEqual(HttpRedirectDecision.RefusedLocalNetwork, result.Final.Redirect!.Decision);
		Assert.AreEqual(HttpProbe.MaxTargetLength, result.Final.Redirect.Target!.Length);
		Assert.StartsWith("http://inside.example/aaaa", result.Final.Redirect.Target);
	}

	[TestMethod]
	[DataRow("http://93.184.216.40/ok")]
	[DataRow("http://[2606:2800:220:1:248:1893:25c8:1946]/ok")]
	[DataRow("http://b.example/ok")]
	[DataRow("http://[::ffff:93.184.216.40]/ok")]
	public async Task A_redirect_from_the_internet_to_the_internet_is_followed(string location)
	{
		await using HttpTestServer server = new((_, index) => index is 0 ? Redirecting(location) : HttpTestReply.Ok());

		HttpProbeResult result = await RunAsync(server, "http://a.example/");

		Assert.AreEqual(HttpProbeOutcome.Completed, result.Outcome);
		Assert.HasCount(2, result.Hops);
	}

	[TestMethod]
	[DataRow("http://127.0.0.1/inner")]
	[DataRow("http://inside.example/inner")]
	[DataRow("http://mixed.example/inner")]
	[DataRow("http://[::1]/inner")]
	public async Task A_redirect_to_this_computer_is_followed_when_the_caller_allows_it(string location)
	{
		await using HttpTestServer server = new((_, index) => index is 0 ? Redirecting(location) : HttpTestReply.Ok("inside"));

		HttpProbeResult result = await RunAsync(server, "http://a.example/", options: new HttpProbeOptions { AllowRedirectsToLocalNetwork = true });

		Assert.AreEqual(HttpProbeOutcome.Completed, result.Outcome);
		Assert.HasCount(2, result.Hops);
		Assert.AreEqual("inside", result.Final.Response!.Body.Text);
	}

	[TestMethod]
	public async Task A_request_that_began_in_the_local_network_may_be_redirected_inside_it()
	{
		await using HttpTestServer server = new((_, index) => index is 0 ? Redirecting("http://127.0.0.1/inner") : HttpTestReply.Ok("inside"));

		HttpProbeResult result = await RunAsync(server, "http://inside.example/");

		Assert.AreEqual(HttpProbeOutcome.Completed, result.Outcome);
		Assert.HasCount(2, result.Hops);
	}

	[TestMethod]
	public async Task A_redirect_from_the_internet_through_the_local_network_and_out_again_is_stopped_at_the_way_in()
	{
		await using HttpTestServer server = new((_, index) => index switch
		{
			0 => Redirecting("http://b.example/one"),
			_ => Redirecting("http://inside.example/two"),
		});

		HttpProbeResult result = await RunAsync(server, "http://a.example/");

		Assert.AreEqual(HttpProbeOutcome.RedirectRefused, result.Outcome);
		Assert.HasCount(2, result.Hops);
		Assert.AreEqual(HttpRedirectDecision.Followed, result.Hops[0].Redirect!.Decision);
		Assert.AreEqual(HttpRedirectDecision.RefusedLocalNetwork, result.Hops[1].Redirect!.Decision);
	}

	[TestMethod]
	public async Task A_name_that_changes_its_address_between_the_redirect_and_its_use_is_judged_by_the_address_that_is_used()
	{
		await using HttpTestServer server = new((_, index) => index is 0 ? Redirecting("http://rebind.example/second") : HttpTestReply.Ok("must not be reached"));

		int lookups = 0;
		ScriptedResolver resolver = new((host, _) => ValueTask.FromResult(new Resolution(NameResolution.Resolved, [IPAddress.Parse(Interlocked.Increment(ref lookups) is 1 ? "93.184.216.34" : "10.0.0.9")], null)));
		ScriptedConnector connector = HttpTestNetwork.ConnectorTo(server);

		HttpProbeResult result = await new HttpProbe(resolver, connector, TimeProvider.System).ProbeAsync(Request("http://rebind.example/first"), cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(HttpProbeOutcome.RedirectRefused, result.Outcome);
		Assert.AreEqual(HttpRedirectDecision.RefusedLocalNetwork, result.Final.Redirect!.Decision);
		Assert.AreEqual(2, lookups);
		CollectionAssert.AreEqual(new[] { "93.184.216.34:80" }, connector.Endpoints.Select(static e => e.ToString()).ToArray());
		Assert.AreEqual(1, server.Accepted);
	}

	[TestMethod]
	public async Task The_address_that_is_judged_is_one_of_those_that_could_be_connected_to_even_beyond_the_ones_that_are_tried()
	{
		await using HttpTestServer server = new((_, index) => index is 0 ? Redirecting("http://late.example/") : HttpTestReply.Ok("must not be reached"));

		ScriptedResolver resolver = new((host, _) => ValueTask.FromResult(new Resolution(
			NameResolution.Resolved,
			host is "late.example" ? [IPAddress.Parse("93.184.216.50"), IPAddress.Parse("93.184.216.51"), IPAddress.Parse("10.0.0.9")] : [IPAddress.Parse("93.184.216.34")],
			null)));

		HttpProbeResult result = await new HttpProbe(resolver, HttpTestNetwork.ConnectorTo(server), TimeProvider.System).ProbeAsync(Request("http://first.example/"), new HttpProbeOptions { MaxAddresses = 2 }, TestContext.CancellationToken);

		Assert.AreEqual(HttpProbeOutcome.RedirectRefused, result.Outcome);
		Assert.AreEqual(1, server.Accepted);
	}

	// ---- when a later request fails -----------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task A_name_in_a_redirect_that_does_not_exist_ends_the_probe_with_that_failure_and_keeps_the_hops_before_it()
	{
		await using HttpTestServer server = new(Redirecting("http://unknown.example/"));

		HttpProbeResult result = await RunAsync(server, "http://a.example/");

		Assert.AreEqual(HttpProbeOutcome.ResolveFailed, result.Outcome);
		Assert.HasCount(2, result.Hops);
		Assert.AreEqual(HttpRedirectDecision.Followed, result.Hops[0].Redirect!.Decision);
		Assert.AreEqual(HttpProbeOutcome.ResolveFailed, result.Final.Outcome);
		Assert.AreEqual("http://unknown.example/", result.Final.Url);
		Assert.AreEqual(HttpPhase.Resolve, result.Final.Phase);
	}

	[TestMethod]
	public async Task The_time_for_the_whole_probe_is_shared_by_all_its_redirects()
	{
		await using HttpTestServer server = new((_, index) => index is 0
			? new HttpTestReply([(TimeSpan.FromMilliseconds(1000), Encoding.Latin1.GetBytes("HTTP/1.1 302 Found\r\nLocation: /next\r\nContent-Length: 0\r\n\r\n"))])
			: new HttpTestReply([(TimeSpan.FromMilliseconds(1000), Encoding.Latin1.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 0\r\n\r\n"))]));

		HttpProbeResult result = await RunAsync(server, "http://a.example/", options: new HttpProbeOptions { TotalTimeout = TimeSpan.FromMilliseconds(1600) });

		Assert.AreEqual(HttpProbeOutcome.TimedOut, result.Outcome);
		Assert.HasCount(2, result.Hops);
		Assert.AreEqual(HttpRedirectDecision.Followed, result.Hops[0].Redirect!.Decision);
		Assert.AreEqual(HttpPhase.ResponseHeaders, result.Final.Phase);
		Assert.IsGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(1500), result.Total);
	}

	[TestMethod]
	public async Task A_canceled_probe_in_the_middle_of_a_chain_throws_and_closes_the_connection_it_has()
	{
		await using HttpTestServer server = new((_, index) => index is 0 ? Redirecting("/next") : HttpTestReply.Nothing(HttpTestEnd.Hang));

		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
		Task<HttpProbeResult> probe = new HttpProbe(HttpTestNetwork.Resolver(Hosts), HttpTestNetwork.ConnectorTo(server), TimeProvider.System).ProbeAsync(Request("http://a.example/"), cancellationToken: cancel.Token);

		Assert.IsTrue(await server.WaitForRequestsAsync(2, TimeSpan.FromSeconds(10), TestContext.CancellationToken), "The second request never arrived.");

		await cancel.CancelAsync();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(async () => await probe);
		Assert.IsTrue(await server.WaitForEndedAsync(1, TimeSpan.FromSeconds(10), TestContext.CancellationToken), "The connection was not closed.");
	}
}
