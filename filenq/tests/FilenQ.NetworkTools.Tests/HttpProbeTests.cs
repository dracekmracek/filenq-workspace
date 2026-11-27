// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using FilenQ.NetworkTools.Http;
using FilenQ.NetworkTools.Tls;

namespace FilenQ.NetworkTools.Tests;

/// <summary>The probe against real servers on the loopback address: what it sends, what it shows and how it fails.</summary>
[TestClass]
public sealed class HttpProbeTests
{
	public TestContext TestContext { get; set; } = null!;

	private static HttpProbeRequest Request(string url, string? method = null, IEnumerable<HttpHeader>? headers = null, string? body = null)
		=> HttpProbeRequest.Create(url, method, headers, body is null ? default : Encoding.UTF8.GetBytes(body));

	private Task<HttpProbeResult> RunAsync(HttpTestServer server, string path = "/", string? method = null, IEnumerable<HttpHeader>? headers = null, string? body = null, HttpProbeOptions? options = null)
		=> new HttpProbe().ProbeAsync(Request($"http://127.0.0.1:{server.Port}{path}", method, headers, body), options, TestContext.CancellationToken);

	private static string Shown(HttpResponse response)
		=> string.Join("|", response.Headers.Select(static h => $"{h.Name}={h.Value}"));

	// ---- a complete answer --------------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task A_get_is_answered_and_the_result_describes_the_whole_exchange()
	{
		await using HttpTestServer server = new(HttpTestReply.Ok("hello", "X-Custom:   padded value "));

		HttpProbeResult result = await RunAsync(server);

		Assert.AreEqual(HttpProbeOutcome.Completed, result.Outcome);
		Assert.HasCount(1, result.Hops);

		HttpHop hop = result.Final;

		Assert.AreSame(result.Hops[0], hop);
		Assert.AreEqual($"http://127.0.0.1:{server.Port}/", hop.Url);
		Assert.AreEqual("GET", hop.Method);
		Assert.AreEqual(HttpProbeOutcome.Completed, hop.Outcome);
		Assert.IsNull(hop.Phase);
		Assert.IsNull(hop.FailureDetail);
		Assert.IsNull(hop.Received);
		Assert.AreEqual(NameResolution.NotNeeded, hop.Resolution);
		Assert.AreEqual(IPAddress.Loopback, hop.Address);
		Assert.HasCount(1, hop.Attempts);
		Assert.AreEqual(TcpAttemptOutcome.Connected, hop.Attempts[0].Outcome);
		Assert.IsNull(hop.Tls);
		Assert.IsNull(hop.Redirect);
		Assert.IsEmpty(hop.WithheldHeaders);

		HttpResponse response = hop.Response!;

		Assert.AreEqual(200, response.StatusCode);
		Assert.AreEqual("OK", response.ReasonPhrase);
		Assert.AreEqual("HTTP/1.1", response.Version);
		Assert.AreEqual("Content-Type=text/plain; charset=utf-8|Content-Length=5|X-Custom=padded value", Shown(response));
		Assert.IsFalse(response.HeadersCut);

		HttpBody body = response.Body;

		Assert.AreEqual(HttpBodyFraming.ContentLength, body.Framing);
		Assert.AreEqual(5, body.BytesRead);
		Assert.AreEqual(5L, body.Length);
		Assert.AreEqual(HttpBodyEnd.Complete, body.End);
		Assert.IsTrue(body.Complete);
		Assert.IsFalse(body.Truncated);
		Assert.IsTrue(body.IsText);
		Assert.AreEqual("hello", body.Text);
		Assert.IsNull(body.FirstBytes);

		Assert.AreEqual(TimeSpan.Zero, hop.Timings.Resolve);
		Assert.AreEqual(TimeSpan.Zero, hop.Timings.Handshake);
		Assert.IsGreaterThanOrEqualTo(hop.Timings.Connect + hop.Timings.Send + hop.Timings.FirstByte + hop.Timings.Download, hop.Timings.Total);
		Assert.IsGreaterThanOrEqualTo(hop.Timings.Total, result.Total);
	}

	[TestMethod]
	public async Task The_server_sees_the_request_exactly_as_the_probe_writes_it()
	{
		await using HttpTestServer server = new(HttpTestReply.Ok());

		_ = await RunAsync(server, "/a%20b?c=1");

		HttpTestRequest request = server.Requests.Single();

		Assert.AreEqual("GET", request.Method);
		Assert.AreEqual("/a%20b?c=1", request.Target);
		CollectionAssert.AreEqual(new[] { "Host", "User-Agent", "Accept", "Accept-Encoding", "Connection" }, request.HeaderNames.ToArray());
		Assert.AreEqual($"127.0.0.1:{server.Port}", request.Header("Host"));
		Assert.AreEqual("FilenQ-Probe/1", request.Header("User-Agent"));
		Assert.AreEqual("*/*", request.Header("Accept"));
		Assert.AreEqual("identity", request.Header("Accept-Encoding"));
		Assert.AreEqual("close", request.Header("Connection"));
		Assert.IsEmpty(request.Body);
	}

	[TestMethod]
	public async Task The_headers_that_a_person_gives_are_sent_in_their_order_and_replace_the_defaults_of_the_same_name()
	{
		await using HttpTestServer server = new(HttpTestReply.Ok());

		_ = await RunAsync(server, headers: [new HttpHeader("Authorization", "Bearer abc"), new HttpHeader("User-Agent", "mine/2"), new HttpHeader("X-Trace", "1"), new HttpHeader("Host", "virtual.example")]);

		HttpTestRequest request = server.Requests.Single();

		CollectionAssert.AreEqual(new[] { "Host", "Authorization", "User-Agent", "X-Trace", "Accept", "Accept-Encoding", "Connection" }, request.HeaderNames.ToArray());
		Assert.AreEqual("virtual.example", request.Header("Host"));
		Assert.AreEqual("Bearer abc", request.Header("Authorization"));
		Assert.AreEqual("mine/2", request.Header("User-Agent"));
		Assert.AreEqual("1", request.Header("X-Trace"));
	}

	[TestMethod]
	[DataRow("POST")]
	[DataRow("PUT")]
	[DataRow("PATCH")]
	[DataRow("DELETE")]
	public async Task A_body_is_sent_with_its_length_and_the_headers_that_describe_it(string method)
	{
		await using HttpTestServer server = new((request, _) => HttpTestReply.Ok($"{request.Method}:{request.BodyText}:{request.Header("Content-Length")}:{request.Header("Content-Type")}"));

		HttpProbeResult result = await RunAsync(server, method: method, headers: [new HttpHeader("Content-Type", "text/plain")], body: "pay\u00e9load");

		Assert.AreEqual(HttpProbeOutcome.Completed, result.Outcome);
		Assert.AreEqual($"{method}:pay\u00e9load:9:text/plain", result.Final.Response!.Body.Text);
		Assert.AreEqual("pay\u00e9load", server.Requests.Single().BodyText);
	}

	[TestMethod]
	public async Task A_post_without_a_body_says_that_it_has_none_and_a_get_does_not_say_anything_about_one()
	{
		await using HttpTestServer server = new(HttpTestReply.Ok());

		_ = await RunAsync(server, method: "POST");
		_ = await RunAsync(server, method: "GET");

		Assert.AreEqual("0", server.Requests[0].Header("Content-Length"));
		Assert.IsNull(server.Requests[1].Header("Content-Length"));
	}

	[TestMethod]
	public async Task A_body_of_one_mebibyte_is_sent_whole()
	{
		await using HttpTestServer server = new((request, _) => HttpTestReply.Ok(request.Body.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)));

		HttpProbeResult result = await new HttpProbe().ProbeAsync(
			HttpProbeRequest.Create($"http://127.0.0.1:{server.Port}/", "POST", body: new byte[HttpProbeRequest.MaxBodyBytes]),
			cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual("1048576", result.Final.Response!.Body.Text);
	}

	// ---- the forms that an answer has ---------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task The_answer_to_a_head_request_has_its_headers_and_no_body_whatever_the_length_that_it_declares()
	{
		await using HttpTestServer server = new(HttpTestReply.Raw("HTTP/1.1 200 OK\r\nContent-Type: text/html\r\nContent-Length: 1234\r\n\r\n"));

		HttpProbeResult result = await RunAsync(server, method: "HEAD");

		HttpResponse response = result.Final.Response!;

		Assert.AreEqual(HttpProbeOutcome.Completed, result.Outcome);
		Assert.AreEqual("HEAD", result.Final.Method);
		Assert.AreEqual("Content-Type=text/html|Content-Length=1234", Shown(response));
		Assert.AreEqual(HttpBodyFraming.None, response.Body.Framing);
		Assert.AreEqual(0, response.Body.BytesRead);
		Assert.AreEqual(0L, response.Body.Length);
		Assert.IsTrue(response.Body.Complete);
		Assert.IsTrue(response.Body.IsText);
		Assert.AreEqual(string.Empty, response.Body.Text);
	}

	[TestMethod]
	public async Task A_chunked_answer_is_joined_and_the_length_is_known_at_its_end()
	{
		await using HttpTestServer server = new(HttpTestReply.Chunked("Hello, ", "w\u00f6rld", "!"));

		HttpBody body = (await RunAsync(server)).Final.Response!.Body;

		Assert.AreEqual(HttpBodyFraming.Chunked, body.Framing);
		Assert.AreEqual("Hello, w\u00f6rld!", body.Text);
		Assert.AreEqual(14, body.BytesRead);
		Assert.AreEqual(14L, body.Length);
		Assert.IsTrue(body.Complete);
	}

	[TestMethod]
	public async Task An_answer_that_ends_with_the_connection_is_read_to_its_end_and_http_1_0_is_named_as_such()
	{
		await using HttpTestServer server = new(HttpTestReply.Raw("HTTP/1.0 200 OK\r\nContent-Type: text/plain\r\n\r\nuntil the end"));

		HttpResponse response = (await RunAsync(server)).Final.Response!;

		Assert.AreEqual("HTTP/1.0", response.Version);
		Assert.AreEqual(HttpBodyFraming.UntilClose, response.Body.Framing);
		Assert.AreEqual("until the end", response.Body.Text);
		Assert.AreEqual(13L, response.Body.Length);
		Assert.IsTrue(response.Body.Complete);
	}

	[TestMethod]
	[DataRow("HTTP/1.1 204 No Content\r\n\r\n", 204, "No Content")]
	[DataRow("HTTP/1.1 304 Not Modified\r\nETag: \"abc\"\r\nContent-Length: 5\r\n\r\n", 304, "Not Modified")]
	[DataRow("HTTP/1.1 200\r\nContent-Length: 0\r\n\r\n", 200, "")]
	public async Task An_answer_without_a_body_is_complete_and_a_missing_reason_is_empty(string answer, int status, string reason)
	{
		await using HttpTestServer server = new(HttpTestReply.Raw(answer));

		HttpProbeResult result = await RunAsync(server);

		Assert.AreEqual(HttpProbeOutcome.Completed, result.Outcome);
		Assert.AreEqual(status, result.Final.Response!.StatusCode);
		Assert.AreEqual(reason, result.Final.Response.ReasonPhrase);
		Assert.AreEqual(0, result.Final.Response.Body.BytesRead);
		Assert.IsTrue(result.Final.Response.Body.Complete);
	}

	[TestMethod]
	[DataRow(400)]
	[DataRow(404)]
	[DataRow(500)]
	[DataRow(503)]
	public async Task An_error_status_is_an_answer_and_not_a_failure_of_the_probe(int status)
	{
		await using HttpTestServer server = new(HttpTestReply.Status(status, "Whatever", "the reason"));

		HttpProbeResult result = await RunAsync(server);

		Assert.AreEqual(HttpProbeOutcome.Completed, result.Outcome);
		Assert.AreEqual(HttpProbeOutcome.Completed, result.Final.Outcome);
		Assert.AreEqual(status, result.Final.Response!.StatusCode);
		Assert.AreEqual("the reason", result.Final.Response.Body.Text);
		Assert.IsNull(result.Final.Redirect);
	}

	[TestMethod]
	public async Task An_interim_answer_before_the_final_one_is_not_the_answer()
	{
		await using HttpTestServer server = new(HttpTestReply.Raw("HTTP/1.1 100 Continue\r\n\r\nHTTP/1.1 200 OK\r\nContent-Length: 2\r\n\r\nok"));

		HttpResponse response = (await RunAsync(server)).Final.Response!;

		Assert.AreEqual(200, response.StatusCode);
		Assert.AreEqual("ok", response.Body.Text);
	}

	// ---- how a body is shown ------------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task Text_is_shown_with_its_line_breaks_and_without_what_could_move_a_cursor()
	{
		await using HttpTestServer server = new(HttpTestReply.Ok("line1\r\nline2\u001b[2J\u202e\ttab"));

		HttpBody body = (await RunAsync(server)).Final.Response!.Body;

		Assert.IsTrue(body.IsText);
		Assert.AreEqual("line1\nline2?[2J?\ttab", body.Text);
	}

	[TestMethod]
	public async Task A_body_that_is_not_text_is_shown_as_its_first_64_bytes_in_hexadecimal()
	{
		byte[] data = [.. Enumerable.Range(0, 100).Select(static i => (byte)(0x80 + i))];
		string head = "HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nContent-Length: 100\r\n\r\n";
		await using HttpTestServer server = new(HttpTestReply.Binary([.. Encoding.Latin1.GetBytes(head), .. data]));

		HttpBody body = (await RunAsync(server)).Final.Response!.Body;

		Assert.IsFalse(body.IsText);
		Assert.IsNull(body.Text);
		Assert.AreEqual(100, body.BytesRead);
		Assert.AreEqual(string.Join(' ', data.Take(64).Select(static b => b.ToString("x2", System.Globalization.CultureInfo.InvariantCulture))), body.FirstBytes);
	}

	[TestMethod]
	public async Task A_nul_makes_a_body_binary()
	{
		await using HttpTestServer server = new(HttpTestReply.Binary([.. Encoding.Latin1.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 3\r\n\r\n"), (byte)'a', 0, (byte)'b']));

		HttpBody body = (await RunAsync(server)).Final.Response!.Body;

		Assert.IsFalse(body.IsText);
		Assert.AreEqual("61 00 62", body.FirstBytes);
	}

	[TestMethod]
	public async Task A_body_longer_than_the_limit_is_cut_and_says_so_and_how_long_it_is()
	{
		await using HttpTestServer server = new(HttpTestReply.Ok("0123456789abcdefghij0123456789"));

		HttpProbeResult result = await RunAsync(server, options: new HttpProbeOptions { MaxResponseBodyBytes = 10 });

		HttpBody body = result.Final.Response!.Body;

		Assert.AreEqual(HttpProbeOutcome.Completed, result.Outcome);
		Assert.AreEqual(10, body.BytesRead);
		Assert.AreEqual(30L, body.Length);
		Assert.AreEqual(HttpBodyEnd.LimitReached, body.End);
		Assert.IsTrue(body.Truncated);
		Assert.IsFalse(body.Complete);
		Assert.AreEqual("0123456789", body.Text);
	}

	[TestMethod]
	public async Task Half_of_a_character_at_the_cut_of_a_body_is_left_out_and_the_body_is_still_text()
	{
		await using HttpTestServer server = new(HttpTestReply.Ok("\u00e9\u00e9\u00e9\u00e9\u00e9"));

		HttpBody body = (await RunAsync(server, options: new HttpProbeOptions { MaxResponseBodyBytes = 5 })).Final.Response!.Body;

		Assert.IsTrue(body.IsText);
		Assert.AreEqual("\u00e9\u00e9", body.Text);
		Assert.AreEqual(5, body.BytesRead);
		Assert.IsTrue(body.Truncated);
	}

	[TestMethod]
	[DataRow(0, true)]
	[DataRow(1, false)]
	[DataRow(5, false)]
	public async Task A_body_of_the_largest_size_that_can_be_asked_for_is_complete_and_one_byte_more_is_cut(int extra, bool complete)
	{
		string text = new('x', HttpProbeOptions.MaxResponseBodyLimit + extra);

		await using HttpTestServer server = new(HttpTestReply.Ok(text));

		HttpBody body = (await RunAsync(server, options: new HttpProbeOptions { MaxResponseBodyBytes = HttpProbeOptions.MaxResponseBodyLimit })).Final.Response!.Body;

		Assert.AreEqual(HttpProbeOptions.MaxResponseBodyLimit, body.BytesRead);
		Assert.AreEqual(text.Length, body.Length);
		Assert.AreEqual(complete ? HttpBodyEnd.Complete : HttpBodyEnd.LimitReached, body.End);
		Assert.AreEqual(complete, body.Complete);
		Assert.IsTrue(body.IsText);
		Assert.AreEqual(HttpProbeOptions.MaxResponseBodyLimit, body.Text!.Length);
	}

	[TestMethod]
	public async Task An_empty_body_is_empty_text()
	{
		await using HttpTestServer server = new(HttpTestReply.Ok());

		HttpBody body = (await RunAsync(server)).Final.Response!.Body;

		Assert.IsTrue(body.IsText);
		Assert.AreEqual(string.Empty, body.Text);
		Assert.AreEqual(0, body.BytesRead);
		Assert.AreEqual(0L, body.Length);
		Assert.IsTrue(body.Complete);
	}

	// ---- how the headers of an answer are shown -----------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task The_values_of_the_headers_are_made_safe_and_the_reason_too()
	{
		byte[] answer = [.. Encoding.UTF8.GetBytes("HTTP/1.1 200 \u001b[31mOK\u0007\r\nX-Evil: a\u001b[31mb\u202ec\r\nX-Text: caf\u00e9 \u4e2d\r\nContent-Length: 0\r\n\r\n")];
		await using HttpTestServer server = new(HttpTestReply.Binary(answer));

		HttpResponse response = (await RunAsync(server)).Final.Response!;

		Assert.AreEqual("?[31mOK?", response.ReasonPhrase);
		Assert.AreEqual("X-Evil=a?[31mb?c|X-Text=caf\u00e9 \u4e2d|Content-Length=0", Shown(response));
	}

	[TestMethod]
	public async Task A_long_value_and_a_long_reason_are_cut()
	{
		string value = new('v', 5000);
		await using HttpTestServer server = new(HttpTestReply.Raw($"HTTP/1.1 200 {new string('r', 300)}\r\nX-Long: {value}\r\nContent-Length: 0\r\n\r\n"));

		HttpResponse response = (await RunAsync(server)).Final.Response!;
		string shown = response.Headers[0].Value;

		Assert.AreEqual(HttpProbe.MaxHeaderValueLength, shown.Length);
		Assert.AreEqual(new string('v', 1023) + "\u2026", shown);
		Assert.AreEqual(HttpProbe.MaxReasonLength, response.ReasonPhrase.Length);
		Assert.AreEqual(new string('r', 127) + "\u2026", response.ReasonPhrase);
	}

	[TestMethod]
	public async Task A_value_of_exactly_the_limit_is_not_cut()
	{
		await using HttpTestServer server = new(HttpTestReply.Raw($"HTTP/1.1 200 {new string('r', 128)}\r\nX-Long: {new string('v', 1024)}\r\nContent-Length: 0\r\n\r\n"));

		HttpResponse response = (await RunAsync(server)).Final.Response!;

		Assert.AreEqual(new string('v', 1024), response.Headers[0].Value);
		Assert.AreEqual(new string('r', 128), response.ReasonPhrase);
	}

	[TestMethod]
	public async Task At_most_100_headers_are_shown_in_the_order_they_came_and_the_answer_says_that_there_were_more()
	{
		string headers = string.Concat(Enumerable.Range(0, 150).Select(static i => $"X-{i}: {i}\r\n"));
		await using HttpTestServer server = new(HttpTestReply.Raw($"HTTP/1.1 200 OK\r\n{headers}Content-Length: 2\r\n\r\nok"));

		HttpResponse response = (await RunAsync(server)).Final.Response!;

		Assert.HasCount(HttpProbe.MaxResponseHeaders, response.Headers);
		Assert.IsTrue(response.HeadersCut);
		Assert.AreEqual("X-0", response.Headers[0].Name);
		Assert.AreEqual("X-99", response.Headers[99].Name);
		Assert.AreEqual("ok", response.Body.Text);
	}

	[TestMethod]
	public async Task Exactly_100_headers_are_all_shown_and_not_called_cut()
	{
		string headers = string.Concat(Enumerable.Range(0, 99).Select(static i => $"X-{i}: {i}\r\n"));
		await using HttpTestServer server = new(HttpTestReply.Raw($"HTTP/1.1 200 OK\r\n{headers}Content-Length: 0\r\n\r\n"));

		HttpResponse response = (await RunAsync(server)).Final.Response!;

		Assert.HasCount(100, response.Headers);
		Assert.IsFalse(response.HeadersCut);
	}

	[TestMethod]
	public async Task One_header_more_than_100_is_enough_to_say_that_the_answer_was_cut()
	{
		string headers = string.Concat(Enumerable.Range(0, 100).Select(static i => $"X-{i}: {i}\r\n"));
		await using HttpTestServer server = new(HttpTestReply.Raw($"HTTP/1.1 200 OK\r\n{headers}Content-Length: 0\r\n\r\n"));

		HttpResponse response = (await RunAsync(server)).Final.Response!;

		Assert.HasCount(100, response.Headers);
		Assert.IsTrue(response.HeadersCut);
	}

	[TestMethod]
	public async Task The_headers_that_come_after_the_hundredth_still_frame_the_body()
	{
		string headers = string.Concat(Enumerable.Range(0, 120).Select(static i => $"X-{i}: {i}\r\n"));
		await using HttpTestServer server = new(HttpTestReply.Raw($"HTTP/1.1 200 OK\r\n{headers}Content-Length: 5\r\n\r\nhelloEXTRA"));

		HttpBody body = (await RunAsync(server)).Final.Response!.Body;

		Assert.AreEqual(HttpBodyFraming.ContentLength, body.Framing);
		Assert.AreEqual("hello", body.Text);
	}

	[TestMethod]
	public async Task Headers_with_the_same_name_are_all_shown()
	{
		await using HttpTestServer server = new(HttpTestReply.Ok("x", "Set-Cookie: a=1", "Set-Cookie: b=2"));

		Assert.AreEqual("Content-Type=text/plain; charset=utf-8|Content-Length=1|Set-Cookie=a=1|Set-Cookie=b=2", Shown((await RunAsync(server)).Final.Response!));
	}

	// ---- an answer that is not one ------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task A_server_that_does_not_speak_http_is_a_protocol_error_that_shows_what_it_said()
	{
		await using HttpTestServer server = new(HttpTestReply.Raw("SSH-2.0-OpenSSH_9.6\r\n", HttpTestEnd.Hang));

		HttpProbeResult result = await RunAsync(server);

		Assert.AreEqual(HttpProbeOutcome.ProtocolError, result.Outcome);
		Assert.AreEqual(HttpProbeOutcome.ProtocolError, result.Final.Outcome);
		Assert.AreEqual(HttpPhase.ResponseHeaders, result.Final.Phase);
		Assert.AreEqual("The server did not answer with HTTP.", result.Final.FailureDetail);
		Assert.AreEqual("SSH-2.0-OpenSSH_9.6", result.Final.Received);
		Assert.IsNull(result.Final.Response);
		Assert.AreEqual(IPAddress.Loopback, result.Final.Address);
	}

	[TestMethod]
	public async Task A_server_that_closes_without_answering_is_a_lost_connection()
	{
		await using HttpTestServer server = new(HttpTestReply.Nothing());

		HttpProbeResult result = await RunAsync(server);

		Assert.AreEqual(HttpProbeOutcome.ConnectionLost, result.Outcome);
		Assert.AreEqual(HttpPhase.ResponseHeaders, result.Final.Phase);
		Assert.AreEqual("The connection ended before the server answered.", result.Final.FailureDetail);
		Assert.IsNull(result.Final.Response);
		Assert.IsNull(result.Final.Received);
	}

	[TestMethod]
	public async Task A_server_that_resets_the_connection_is_a_lost_connection()
	{
		await using HttpTestServer server = new(HttpTestReply.Nothing(HttpTestEnd.Reset));

		HttpProbeResult result = await RunAsync(server);

		Assert.AreEqual(HttpProbeOutcome.ConnectionLost, result.Outcome);
		Assert.IsTrue(result.Final.Phase is HttpPhase.ResponseHeaders or HttpPhase.Request, $"{result.Final.Phase}");
		Assert.IsFalse(string.IsNullOrWhiteSpace(result.Final.FailureDetail));
	}

	[TestMethod]
	public async Task A_server_that_stops_in_the_middle_of_the_headers_is_a_lost_connection()
	{
		await using HttpTestServer server = new(HttpTestReply.Raw("HTTP/1.1 200 OK\r\nX-A: 1\r\n"));

		HttpProbeResult result = await RunAsync(server);

		Assert.AreEqual(HttpProbeOutcome.ConnectionLost, result.Outcome);
		Assert.AreEqual(HttpPhase.ResponseHeaders, result.Final.Phase);
		Assert.AreEqual("The connection ended in the headers.", result.Final.FailureDetail);
	}

	[TestMethod]
	public async Task A_head_that_is_not_valid_is_a_protocol_error_that_says_how()
	{
		await using HttpTestServer server = new(HttpTestReply.Raw("HTTP/1.1 200 OK\r\nX-A: 1\r\n folded\r\n\r\n"));

		HttpProbeResult result = await RunAsync(server);

		Assert.AreEqual(HttpProbeOutcome.ProtocolError, result.Outcome);
		Assert.AreEqual(HttpPhase.ResponseHeaders, result.Final.Phase);
		Assert.AreEqual("A header line is folded into the line before it, which HTTP no longer allows.", result.Final.FailureDetail);
		Assert.IsNull(result.Final.Received);
	}

	[TestMethod]
	public async Task A_server_that_is_too_slow_to_finish_its_headers_is_a_timeout_where_the_answer_was_awaited()
	{
		await using HttpTestServer server = new(HttpTestReply.Paced(HttpTestEnd.Hang, (TimeSpan.Zero, "HTTP/1.1 200 OK\r\n"), (TimeSpan.FromSeconds(60), "X-A: 1\r\n\r\n")));

		HttpProbeResult result = await RunAsync(server, options: new HttpProbeOptions { TotalTimeout = TimeSpan.FromMilliseconds(400) });

		Assert.AreEqual(HttpProbeOutcome.TimedOut, result.Outcome);
		Assert.AreEqual(HttpPhase.ResponseHeaders, result.Final.Phase);
		Assert.IsNull(result.Final.Response);
		Assert.IsLessThan(TimeSpan.FromSeconds(10), result.Total);
	}

	[TestMethod]
	public async Task A_server_that_never_answers_is_a_timeout_and_the_connection_is_closed()
	{
		await using HttpTestServer server = new(HttpTestReply.Nothing(HttpTestEnd.Hang));

		HttpProbeResult result = await RunAsync(server, options: new HttpProbeOptions { TotalTimeout = TimeSpan.FromMilliseconds(300) });

		Assert.AreEqual(HttpProbeOutcome.TimedOut, result.Outcome);
		Assert.AreEqual(HttpPhase.ResponseHeaders, result.Final.Phase);
		Assert.IsTrue(await server.WaitForEndedAsync(1, TimeSpan.FromSeconds(10), TestContext.CancellationToken), "The server never saw the connection end.");
	}

	[TestMethod]
	public async Task A_body_that_stops_coming_is_a_timeout_that_keeps_what_came()
	{
		await using HttpTestServer server = new(HttpTestReply.Paced(HttpTestEnd.Hang, (TimeSpan.Zero, "HTTP/1.1 200 OK\r\nContent-Length: 10\r\n\r\nabc")));

		HttpProbeResult result = await RunAsync(server, options: new HttpProbeOptions { TotalTimeout = TimeSpan.FromMilliseconds(400) });

		Assert.AreEqual(HttpProbeOutcome.TimedOut, result.Outcome);
		Assert.AreEqual(HttpPhase.ResponseBody, result.Final.Phase);
		Assert.AreEqual("The body did not come in time.", result.Final.FailureDetail);
		Assert.AreEqual(200, result.Final.Response!.StatusCode);
		Assert.AreEqual("abc", result.Final.Response.Body.Text);
		Assert.AreEqual(HttpBodyEnd.TimedOut, result.Final.Response.Body.End);
		Assert.AreEqual(10L, result.Final.Response.Body.Length);
	}

	[TestMethod]
	public async Task A_body_that_ends_early_is_a_lost_connection_that_keeps_what_came()
	{
		await using HttpTestServer server = new(HttpTestReply.Raw("HTTP/1.1 200 OK\r\nContent-Length: 10\r\n\r\nabc"));

		HttpProbeResult result = await RunAsync(server);

		Assert.AreEqual(HttpProbeOutcome.ConnectionLost, result.Outcome);
		Assert.AreEqual(HttpPhase.ResponseBody, result.Final.Phase);
		Assert.AreEqual("The connection ended before the whole body had come.", result.Final.FailureDetail);
		Assert.AreEqual("abc", result.Final.Response!.Body.Text);
		Assert.AreEqual(HttpBodyEnd.ConnectionLost, result.Final.Response.Body.End);
		Assert.IsFalse(result.Final.Response.Body.Complete);
		Assert.IsFalse(result.Final.Response.Body.Truncated);
	}

	[TestMethod]
	public async Task A_body_that_is_framed_wrongly_is_a_protocol_error_that_says_how_and_keeps_the_head()
	{
		await using HttpTestServer server = new(HttpTestReply.Raw("HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\nX-A: 1\r\n\r\nzz\r\nnot a chunk"));

		HttpProbeResult result = await RunAsync(server);

		Assert.AreEqual(HttpProbeOutcome.ProtocolError, result.Outcome);
		Assert.AreEqual(HttpPhase.ResponseBody, result.Final.Phase);
		Assert.AreEqual("A chunk of the body does not start with its length in hexadecimal.", result.Final.FailureDetail);
		Assert.AreEqual(200, result.Final.Response!.StatusCode);
		Assert.AreEqual(HttpBodyEnd.Malformed, result.Final.Response.Body.End);
		Assert.AreEqual("Transfer-Encoding=chunked|X-A=1", Shown(result.Final.Response));
	}

	[TestMethod]
	public async Task A_body_with_two_lengths_is_a_protocol_error()
	{
		await using HttpTestServer server = new(HttpTestReply.Raw("HTTP/1.1 200 OK\r\nContent-Length: 5\r\nContent-Length: 6\r\n\r\nhello!"));

		HttpProbeResult result = await RunAsync(server);

		Assert.AreEqual(HttpProbeOutcome.ProtocolError, result.Outcome);
		Assert.AreEqual("The answer has two different Content-Length values.", result.Final.FailureDetail);
		Assert.AreEqual(string.Empty, result.Final.Response!.Body.Text);
	}

	[TestMethod]
	public async Task An_error_answer_to_a_large_body_is_shown()
	{
		await using HttpTestServer server = new(HttpTestReply.Raw("HTTP/1.1 413 Payload Too Large\r\nContent-Length: 0\r\n\r\n"));

		HttpProbeResult result = await new HttpProbe().ProbeAsync(
			HttpProbeRequest.Create($"http://127.0.0.1:{server.Port}/", "POST", body: new byte[HttpProbeRequest.MaxBodyBytes]),
			cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(HttpProbeOutcome.Completed, result.Outcome);
		Assert.AreEqual(413, result.Final.Response!.StatusCode);
	}

	[TestMethod]
	public async Task A_server_that_answers_and_closes_before_the_request_was_written_is_still_heard()
	{
		// The kinds of failure that a stream reports for a connection that is gone: a socket gives its own exception, the others wrap it, a stream that was disposed says so.
		Exception[] failures = [new IOException("Broken pipe"), new SocketException((int)SocketError.ConnectionReset), new ObjectDisposedException("connection")];

		foreach (Exception failure in failures)
		{
			ScriptedConnector connector = new((_, _) => ValueTask.FromResult<Stream>(new BrokenWriteStream(ScriptedStream.Saying("HTTP/1.1 401 Unauthorized\r\nContent-Length: 0\r\n\r\n"), failure)));

			HttpProbeResult result = await new HttpProbe(ScriptedResolver.Answering(IPAddress.Parse("8.8.8.8")), connector, TimeProvider.System).ProbeAsync(Request("http://early.example/", "POST", body: "payload"), cancellationToken: TestContext.CancellationToken);

			Assert.AreEqual(HttpProbeOutcome.Completed, result.Outcome, failure.GetType().Name);
			Assert.AreEqual(401, result.Final.Response!.StatusCode, failure.GetType().Name);
		}
	}

	[TestMethod]
	public async Task A_request_that_could_not_be_written_and_got_no_answer_is_a_lost_connection_in_the_request_phase_with_the_reason_that_it_could_not_be_written()
	{
		Exception[] failures = [new IOException("Broken pipe"), new SocketException((int)SocketError.ConnectionReset), new ObjectDisposedException("connection")];

		foreach (Exception failure in failures)
		{
			ScriptedConnector connector = new((_, _) => ValueTask.FromResult<Stream>(new BrokenWriteStream(ScriptedStream.Saying(string.Empty), failure)));

			HttpProbeResult result = await new HttpProbe(ScriptedResolver.Answering(IPAddress.Parse("8.8.8.8")), connector, TimeProvider.System).ProbeAsync(Request("http://early.example/"), cancellationToken: TestContext.CancellationToken);

			Assert.AreEqual(HttpProbeOutcome.ConnectionLost, result.Outcome, failure.GetType().Name);
			Assert.AreEqual(HttpPhase.Request, result.Final.Phase, failure.GetType().Name);
			Assert.IsNotNull(result.Final.FailureDetail, failure.GetType().Name);
		}

		// The text of the reason is the one the stream gave.
		ScriptedConnector broken = new((_, _) => ValueTask.FromResult<Stream>(new BrokenWriteStream(ScriptedStream.Saying(string.Empty), new IOException("Broken pipe"))));

		HttpProbeResult last = await new HttpProbe(ScriptedResolver.Answering(IPAddress.Parse("8.8.8.8")), broken, TimeProvider.System).ProbeAsync(Request("http://early.example/"), cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual("Broken pipe", last.Final.FailureDetail);
	}

	[TestMethod]
	public async Task A_connection_that_fails_while_the_answer_is_read_is_lost_in_the_response_phase_whatever_kind_of_failure_the_stream_reports()
	{
		Exception[] failures = [new IOException("Connection reset"), new SocketException((int)SocketError.ConnectionReset), new ObjectDisposedException("connection")];

		foreach (Exception failure in failures)
		{
			ScriptedConnector connector = new((_, _) => ValueTask.FromResult<Stream>(ScriptedStream.Failing(failure)));

			HttpProbeResult result = await new HttpProbe(ScriptedResolver.Answering(IPAddress.Parse("8.8.8.8")), connector, TimeProvider.System).ProbeAsync(Request("http://reset.example/"), cancellationToken: TestContext.CancellationToken);

			Assert.AreEqual(HttpProbeOutcome.ConnectionLost, result.Outcome, failure.GetType().Name);
			Assert.AreEqual(HttpPhase.ResponseHeaders, result.Final.Phase, failure.GetType().Name);
			Assert.IsNotNull(result.Final.FailureDetail, failure.GetType().Name);
		}
	}

	[TestMethod]
	public async Task A_request_is_flushed_after_it_is_written_so_that_a_connection_that_buffers_sends_it()
	{
		byte[]? delivered = null;
		ScriptedConnector connector = new((_, _) => ValueTask.FromResult<Stream>(new FlushOnlyWriteStream(ScriptedStream.Saying("HTTP/1.1 200 OK\r\nContent-Length: 0\r\n\r\n"), data => delivered = data)));

		HttpProbeResult result = await new HttpProbe(ScriptedResolver.Answering(IPAddress.Parse("8.8.8.8")), connector, TimeProvider.System).ProbeAsync(Request("http://flush.example/"), cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(HttpProbeOutcome.Completed, result.Outcome);
		Assert.IsNotNull(delivered, "Nothing was flushed: a connection that buffers would not have sent the request.");
		Assert.StartsWith("GET / HTTP/1.1\r\nHost: flush.example\r\n", Encoding.ASCII.GetString(delivered));
	}

	[TestMethod]
	public async Task The_time_it_takes_to_send_the_request_is_measured_between_two_readings_of_the_clock()
	{
		TimeSpan step = TimeSpan.FromMilliseconds(7);
		ScriptedConnector connector = new((_, _) => ValueTask.FromResult<Stream>(ScriptedStream.Saying("HTTP/1.1 200 OK\r\nContent-Length: 0\r\n\r\n")));

		HttpProbeResult result = await new HttpProbe(ScriptedResolver.Answering(IPAddress.Parse("8.8.8.8")), connector, new SteppedClock(DateTimeOffset.UtcNow, step)).ProbeAsync(Request("http://stepped.example/"), cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(HttpProbeOutcome.Completed, result.Outcome);
		Assert.AreEqual(step, result.Final.Timings.Send);
	}

	[TestMethod]
	public async Task A_caller_that_cancels_as_a_request_ends_gets_the_cancellation_before_the_name_of_the_redirect_is_looked_up()
	{
		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
		ScriptedResolver resolver = ScriptedResolver.Answering(IPAddress.Parse("93.184.216.34"));
		ScriptedConnector connector = new((_, _) => ValueTask.FromResult<Stream>(new CancelOnDisposeStream(ScriptedStream.Saying("HTTP/1.1 302 Found\r\nLocation: http://b.example/\r\nContent-Length: 0\r\n\r\n"), cancel)));

		_ = await Assert.ThrowsAsync<OperationCanceledException>(async () => await new HttpProbe(resolver, connector, TimeProvider.System).ProbeAsync(Request("http://a.example/"), cancellationToken: cancel.Token));

		Assert.AreEqual(1, resolver.Calls, "The name of the address that the redirect names was looked up after the caller had canceled.");
		Assert.HasCount(1, connector.Endpoints);
	}

	[TestMethod]
	public async Task A_failure_text_that_a_resolver_gives_is_made_safe_and_cut_to_the_length_of_a_shown_text()
	{
		ScriptedResolver resolver = new((_, _) => ValueTask.FromResult(new Resolution(NameResolution.Failed, [], "\u001b" + new string('x', HttpProbe.MaxDetailLength + 100))));

		HttpProbeResult result = await new HttpProbe(resolver, ScriptedConnector.Failing(SocketError.ConnectionRefused), TimeProvider.System).ProbeAsync(Request("http://detail.example/"), cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(HttpProbeOutcome.ResolveFailed, result.Outcome);
		Assert.AreEqual(HttpProbe.MaxDetailLength, result.Final.FailureDetail!.Length);
		Assert.StartsWith("?xxx", result.Final.FailureDetail);
	}

	[TestMethod]
	public async Task A_clock_that_goes_back_does_not_make_the_wait_for_the_first_byte_negative()
	{
		ScriptedConnector connector = new((_, _) => ValueTask.FromResult<Stream>(ScriptedStream.Saying("HTTP/1.1 200 OK\r\nContent-Length: 0\r\n\r\n")));

		HttpProbeResult result = await new HttpProbe(ScriptedResolver.Answering(IPAddress.Parse("8.8.8.8")), connector, new SteppedClock(DateTimeOffset.UtcNow, TimeSpan.FromMilliseconds(-5))).ProbeAsync(Request("http://backwards.example/"), cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(HttpProbeOutcome.Completed, result.Outcome);
		Assert.AreEqual(TimeSpan.Zero, result.Final.Timings.FirstByte);
	}

	[TestMethod]
	public async Task A_body_that_the_connection_cut_off_in_the_middle_of_a_character_is_shown_as_text_as_far_as_it_came()
	{
		// The answer says five bytes and has 'a', 'b' and the first byte of a character that has two.
		byte[] answer = [.. "HTTP/1.1 200 OK\r\nContent-Length: 5\r\n\r\n"u8.ToArray(), (byte)'a', (byte)'b', 0xC3];

		await using HttpTestServer server = new(HttpTestReply.Binary(answer));
		HttpProbeResult result = await RunAsync(server);
		HttpBody body = result.Final.Response!.Body;

		Assert.AreEqual(HttpProbeOutcome.ConnectionLost, result.Outcome);
		Assert.AreEqual(HttpBodyEnd.ConnectionLost, body.End);
		Assert.IsTrue(body.IsText);
		Assert.AreEqual("ab", body.Text);
		Assert.IsNull(body.FirstBytes);
	}

	[TestMethod]
	public async Task A_body_that_ends_in_the_middle_of_a_character_is_text_only_when_the_probe_cut_it()
	{
		// 'a', 'b' and the first byte of a character that has two.
		byte[] head = "HTTP/1.1 200 OK\r\nContent-Length: "u8.ToArray();
		byte[] whole = [.. head, .. "3\r\n\r\n"u8.ToArray(), (byte)'a', (byte)'b', 0xC3];
		byte[] longer = [.. head, .. "4\r\n\r\n"u8.ToArray(), (byte)'a', (byte)'b', 0xC3, 0xA9];

		await using HttpTestServer completeServer = new(HttpTestReply.Binary(whole));
		HttpBody complete = (await RunAsync(completeServer)).Final.Response!.Body;

		Assert.AreEqual(HttpBodyEnd.Complete, complete.End);
		Assert.IsFalse(complete.IsText);
		Assert.IsNotNull(complete.FirstBytes);

		await using HttpTestServer cutServer = new(HttpTestReply.Binary(longer));
		HttpBody cut = (await RunAsync(cutServer, options: new HttpProbeOptions { MaxResponseBodyBytes = 3 })).Final.Response!.Body;

		Assert.AreEqual(HttpBodyEnd.LimitReached, cut.End);
		Assert.IsTrue(cut.IsText);
		Assert.AreEqual("ab", cut.Text);
	}

	[TestMethod]
	public async Task A_request_that_takes_longer_to_write_than_the_time_that_is_left_is_a_timeout_in_the_request_phase()
	{
		ScriptedConnector connector = new((_, _) => ValueTask.FromResult<Stream>(new BrokenWriteStream(ScriptedStream.Silent(), null)));

		HttpProbeResult result = await new HttpProbe(ScriptedResolver.Answering(IPAddress.Parse("8.8.8.8")), connector, TimeProvider.System).ProbeAsync(
			Request("http://slow.example/"),
			new HttpProbeOptions { TotalTimeout = TimeSpan.FromMilliseconds(200) },
			TestContext.CancellationToken);

		Assert.AreEqual(HttpProbeOutcome.TimedOut, result.Outcome);
		Assert.AreEqual(HttpPhase.Request, result.Final.Phase);
		Assert.IsGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(100), result.Final.Timings.Send, "The time spent on a send that the limit cut off is still told.");
	}

	// ---- before there is an answer ------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task A_name_that_does_not_exist_is_a_resolve_failure_and_nothing_is_connected()
	{
		ScriptedResolver resolver = ScriptedResolver.Failing(NameResolution.NotFound);
		ScriptedConnector connector = ScriptedConnector.Failing(SocketError.ConnectionRefused);

		HttpProbeResult result = await new HttpProbe(resolver, connector, TimeProvider.System).ProbeAsync(Request("http://nonexistent.example/"), cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(HttpProbeOutcome.ResolveFailed, result.Outcome);
		Assert.AreEqual(HttpPhase.Resolve, result.Final.Phase);
		Assert.AreEqual(NameResolution.NotFound, result.Final.Resolution);
		Assert.IsNull(result.Final.FailureDetail);
		Assert.IsEmpty(result.Final.Attempts);
		Assert.IsNull(result.Final.Address);
		Assert.IsNull(result.Final.Response);
		Assert.IsEmpty(connector.Endpoints);
		Assert.AreEqual(1, resolver.Calls);
	}

	[TestMethod]
	public async Task The_detail_of_a_failed_lookup_is_shown_made_safe()
	{
		ScriptedResolver resolver = new((_, _) => ValueTask.FromResult(new Resolution(NameResolution.Failed, [], "Some\u001bError")));

		HttpProbeResult result = await new HttpProbe(resolver, ScriptedConnector.Hanging(), TimeProvider.System).ProbeAsync(Request("http://x.example/"), cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(HttpProbeOutcome.ResolveFailed, result.Outcome);
		Assert.AreEqual(NameResolution.Failed, result.Final.Resolution);
		Assert.AreEqual("Some?Error", result.Final.FailureDetail);
	}

	[TestMethod]
	public async Task A_resolver_that_does_not_answer_in_time_is_a_timeout_in_the_resolve_phase()
	{
		HttpProbeResult result = await new HttpProbe(ScriptedResolver.Silent(), ScriptedConnector.Hanging(), TimeProvider.System).ProbeAsync(
			Request("http://silent.example/"),
			new HttpProbeOptions { ResolveTimeout = TimeSpan.FromMilliseconds(150) },
			TestContext.CancellationToken);

		Assert.AreEqual(HttpProbeOutcome.TimedOut, result.Outcome);
		Assert.AreEqual(HttpPhase.Resolve, result.Final.Phase);
		Assert.AreEqual(NameResolution.TimedOut, result.Final.Resolution);
	}

	[TestMethod]
	public async Task A_refused_connection_is_a_connect_failure_with_every_attempt_in_order()
	{
		ScriptedResolver resolver = ScriptedResolver.Answering(IPAddress.Parse("8.8.8.8"), IPAddress.Parse("8.8.4.4"));
		ScriptedConnector connector = ScriptedConnector.Failing(SocketError.ConnectionRefused);

		HttpProbeResult result = await new HttpProbe(resolver, connector, TimeProvider.System).ProbeAsync(Request("http://refused.example:8080/"), cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(HttpProbeOutcome.ConnectFailed, result.Outcome);
		Assert.AreEqual(HttpPhase.Connect, result.Final.Phase);
		Assert.AreEqual(NameResolution.Resolved, result.Final.Resolution);
		Assert.IsNull(result.Final.Address);
		CollectionAssert.AreEqual(new[] { "8.8.8.8", "8.8.4.4" }, result.Final.Attempts.Select(static a => a.Address.ToString()).ToArray());
		Assert.IsTrue(result.Final.Attempts.All(static a => a.Outcome is TcpAttemptOutcome.Refused));
		CollectionAssert.AreEqual(new[] { "8.8.8.8:8080", "8.8.4.4:8080" }, connector.Endpoints.Select(static e => e.ToString()).ToArray());
	}

	[TestMethod]
	public async Task The_next_address_is_tried_when_one_does_not_answer_and_the_one_that_answers_is_the_address_of_the_hop()
	{
		await using HttpTestServer server = new(HttpTestReply.Ok("hi"));

		int calls = 0;
		ScriptedConnector connector = new((_, token) => Interlocked.Increment(ref calls) is 1 ? throw new SocketException((int)SocketError.ConnectionRefused) : HttpTestNetwork.ConnectAsync(server.Port, token));
		ScriptedResolver resolver = ScriptedResolver.Answering(IPAddress.Parse("8.8.8.8"), IPAddress.Parse("8.8.4.4"), IPAddress.Parse("1.1.1.1"));

		HttpProbeResult result = await new HttpProbe(resolver, connector, TimeProvider.System).ProbeAsync(Request("http://two.example/"), cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(HttpProbeOutcome.Completed, result.Outcome);
		Assert.AreEqual(IPAddress.Parse("8.8.4.4"), result.Final.Address);
		CollectionAssert.AreEqual(new[] { TcpAttemptOutcome.Refused, TcpAttemptOutcome.Connected }, result.Final.Attempts.Select(static a => a.Outcome).ToArray());
		Assert.AreEqual(2, connector.Endpoints.Count);
		Assert.AreEqual("hi", result.Final.Response!.Body.Text);
	}

	[TestMethod]
	public async Task Only_as_many_addresses_as_the_option_says_are_tried()
	{
		ScriptedResolver resolver = ScriptedResolver.Answering(IPAddress.Parse("8.8.8.8"), IPAddress.Parse("8.8.4.4"), IPAddress.Parse("1.1.1.1"));
		ScriptedConnector connector = ScriptedConnector.Failing(SocketError.ConnectionRefused);

		HttpProbeResult result = await new HttpProbe(resolver, connector, TimeProvider.System).ProbeAsync(Request("http://many.example/"), new HttpProbeOptions { MaxAddresses = 2 }, TestContext.CancellationToken);

		Assert.HasCount(2, result.Final.Attempts);
		Assert.HasCount(2, connector.Endpoints);
	}

	[TestMethod]
	public async Task A_connection_that_hangs_is_a_failed_attempt_when_the_connect_time_is_used_up()
	{
		HttpProbeResult result = await new HttpProbe(ScriptedResolver.Answering(IPAddress.Parse("8.8.8.8")), ScriptedConnector.Hanging(), TimeProvider.System).ProbeAsync(
			Request("http://hang.example/"),
			new HttpProbeOptions { ConnectTimeout = TimeSpan.FromMilliseconds(150) },
			TestContext.CancellationToken);

		Assert.AreEqual(HttpProbeOutcome.ConnectFailed, result.Outcome);
		Assert.AreEqual(HttpPhase.Connect, result.Final.Phase);
		Assert.AreEqual(TcpAttemptOutcome.TimedOut, result.Final.Attempts.Single().Outcome);
	}

	[TestMethod]
	public async Task A_connection_that_hangs_when_the_time_for_the_whole_probe_is_used_up_is_a_timeout()
	{
		HttpProbeResult result = await new HttpProbe(ScriptedResolver.Answering(IPAddress.Parse("8.8.8.8"), IPAddress.Parse("8.8.4.4")), ScriptedConnector.Hanging(), TimeProvider.System).ProbeAsync(
			Request("http://hang.example/"),
			new HttpProbeOptions { TotalTimeout = TimeSpan.FromMilliseconds(150) },
			TestContext.CancellationToken);

		Assert.AreEqual(HttpProbeOutcome.TimedOut, result.Outcome);
		Assert.AreEqual(HttpPhase.Connect, result.Final.Phase);
		CollectionAssert.AreEqual(new[] { TcpAttemptOutcome.TimedOut, TcpAttemptOutcome.NotTried }, result.Final.Attempts.Select(static a => a.Outcome).ToArray());
		Assert.IsLessThan(TimeSpan.FromSeconds(3), result.Final.Attempts[0].Elapsed, "The attempt was ended by the time limit of the whole probe, not by the (five times longer) limit of its own.");
	}

	[TestMethod]
	public async Task The_time_of_every_attempt_to_connect_is_told_whatever_became_of_it()
	{
		IPAddress refused = IPAddress.Parse("8.8.8.1");
		IPAddress hangs = IPAddress.Parse("8.8.8.2");
		IPAddress answers = IPAddress.Parse("8.8.8.3");

		await using HttpTestServer server = new(HttpTestReply.Ok());
		ScriptedConnector connector = new(async (endpoint, token) =>
		{
			if (endpoint.Address.Equals(hangs))
				await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);

			await Task.Delay(TimeSpan.FromMilliseconds(100), token).ConfigureAwait(false);

			if (endpoint.Address.Equals(refused))
				throw new SocketException((int)SocketError.ConnectionRefused);

			return await HttpTestNetwork.ConnectAsync(server.Port, token).ConfigureAwait(false);
		});

		HttpProbeResult result = await new HttpProbe(ScriptedResolver.Answering(refused, hangs, answers), connector, TimeProvider.System).ProbeAsync(
			Request("http://three.example/"),
			new HttpProbeOptions { ConnectTimeout = TimeSpan.FromSeconds(1) },
			TestContext.CancellationToken);

		Assert.AreEqual(HttpProbeOutcome.Completed, result.Outcome);

		IReadOnlyList<TcpAttempt> attempts = result.Final.Attempts;

		Assert.HasCount(3, attempts);
		Assert.AreEqual(TcpAttemptOutcome.Refused, attempts[0].Outcome);
		Assert.AreEqual(TcpAttemptOutcome.TimedOut, attempts[1].Outcome);
		Assert.AreEqual(TcpAttemptOutcome.Connected, attempts[2].Outcome);
		Assert.IsGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(75), attempts[0].Elapsed);
		Assert.IsGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(900), attempts[1].Elapsed);
		Assert.IsGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(75), attempts[2].Elapsed);
	}

	[TestMethod]
	public async Task A_caller_that_cancels_between_two_addresses_gets_the_cancellation_and_not_a_result()
	{
		using CancellationTokenSource caller = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
		ScriptedConnector connector = new((_, _) =>
		{
			caller.Cancel();

			throw new SocketException((int)SocketError.ConnectionRefused);
		});

		_ = await Assert.ThrowsAsync<OperationCanceledException>(async () => await new HttpProbe(ScriptedResolver.Answering(IPAddress.Parse("8.8.8.8"), IPAddress.Parse("8.8.4.4")), connector, TimeProvider.System).ProbeAsync(
			Request("http://two.example/"),
			cancellationToken: caller.Token));

		Assert.HasCount(1, connector.Endpoints, "The second address was tried although the caller had gone.");
	}

	[TestMethod]
	public async Task A_closed_port_on_the_loopback_address_is_refused()
	{
		int port = LoopbackServer.ClosedPort();

		HttpProbeResult result = await new HttpProbe().ProbeAsync(Request($"http://127.0.0.1:{port}/"), cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(HttpProbeOutcome.ConnectFailed, result.Outcome);
		Assert.AreEqual(TcpAttemptOutcome.Refused, result.Final.Attempts.Single().Outcome);
	}

	// ---- the caller ends it -------------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task A_canceled_probe_throws_and_closes_the_connection()
	{
		await using HttpTestServer server = new(HttpTestReply.Nothing(HttpTestEnd.Hang));

		using CancellationTokenSource cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.CancellationToken);
		Task<HttpProbeResult> probe = new HttpProbe().ProbeAsync(Request($"http://127.0.0.1:{server.Port}/"), cancellationToken: cancel.Token);

		Assert.IsTrue(await server.WaitForRequestsAsync(1, TimeSpan.FromSeconds(10), TestContext.CancellationToken), "The request never arrived.");

		await cancel.CancelAsync();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(async () => await probe);
		Assert.IsTrue(await server.WaitForEndedAsync(1, TimeSpan.FromSeconds(10), TestContext.CancellationToken), "The connection was not closed.");
	}

	[TestMethod]
	public async Task A_probe_that_is_canceled_before_it_starts_does_nothing()
	{
		await using HttpTestServer server = new(HttpTestReply.Ok());

		using CancellationTokenSource cancel = new();
		await cancel.CancelAsync();

		_ = await Assert.ThrowsAsync<OperationCanceledException>(async () => await new HttpProbe().ProbeAsync(Request($"http://127.0.0.1:{server.Port}/"), cancellationToken: cancel.Token));
		Assert.AreEqual(0, server.Accepted);
	}

	// ---- the time that a request takes --------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task The_time_of_the_lookup_and_the_time_of_the_connection_are_told_apart()
	{
		await using HttpTestServer server = new(HttpTestReply.Ok());
		ScriptedResolver resolver = new(async (_, token) =>
		{
			await Task.Delay(TimeSpan.FromMilliseconds(400), token).ConfigureAwait(false);

			return new Resolution(NameResolution.Resolved, [IPAddress.Loopback], null);
		});
		ScriptedConnector connector = new(async (_, token) =>
		{
			await Task.Delay(TimeSpan.FromMilliseconds(400), token).ConfigureAwait(false);

			return await HttpTestNetwork.ConnectAsync(server.Port, token).ConfigureAwait(false);
		});

		HttpHop hop = (await new HttpProbe(resolver, connector, TimeProvider.System).ProbeAsync(Request("http://slow.example/"), cancellationToken: TestContext.CancellationToken)).Final;

		Assert.AreEqual(HttpProbeOutcome.Completed, hop.Outcome);
		Assert.IsGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(350), hop.Timings.Resolve);
		Assert.IsLessThan(TimeSpan.FromMilliseconds(750), hop.Timings.Resolve, "The time of the connection is not the time of the lookup.");
		Assert.IsGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(350), hop.Timings.Connect);
		Assert.IsLessThan(TimeSpan.FromMilliseconds(750), hop.Timings.Connect, "The time of the lookup is not the time of the connection.");
		Assert.AreEqual(TimeSpan.Zero, hop.Timings.Handshake);
		Assert.IsGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(750), hop.Timings.Total);
	}

	[TestMethod]
	public async Task The_time_the_server_takes_and_the_time_the_body_takes_are_told_apart()
	{
		await using HttpTestServer server = new(HttpTestReply.Paced(
			HttpTestEnd.Close,
			(TimeSpan.FromMilliseconds(400), "HTTP/1.1 200 OK\r\nContent-Length: 10\r\n\r\nabc"),
			(TimeSpan.FromMilliseconds(400), "defghij")));

		HttpHop hop = (await RunAsync(server)).Final;

		Assert.AreEqual(HttpProbeOutcome.Completed, hop.Outcome);
		Assert.IsGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(300), hop.Timings.FirstByte);
		Assert.IsGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(300), hop.Timings.Download);
		Assert.IsGreaterThanOrEqualTo(TimeSpan.FromMilliseconds(600), hop.Timings.Total);
		Assert.IsLessThan(TimeSpan.FromMilliseconds(400), hop.Timings.Send + hop.Timings.Connect);

		// The total is measured on its own: the work between the parts takes some time that no part has.
		HttpTimings t = hop.Timings;

		Assert.IsGreaterThan(t.Resolve + t.Connect + t.Handshake + t.Send + t.FirstByte + t.Download, t.Total);
	}

	// ---- the limits that the options have -----------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public void The_options_that_are_not_given_are_the_documented_ones()
	{
		HttpProbeOptions options = new();

		Assert.AreEqual(TimeSpan.FromSeconds(5), options.ResolveTimeout);
		Assert.AreEqual(TimeSpan.FromSeconds(5), options.ConnectTimeout);
		Assert.AreEqual(TimeSpan.FromSeconds(10), options.HandshakeTimeout);
		Assert.AreEqual(TimeSpan.FromSeconds(30), options.TotalTimeout);
		Assert.AreEqual(8, options.MaxAddresses);
		Assert.AreEqual(5, options.MaxRedirects);
		Assert.AreEqual(64 * 1024, options.MaxResponseBodyBytes);
		Assert.IsFalse(options.AllowRedirectsToLocalNetwork);
		Assert.IsNull(options.ServerName);
		Assert.AreEqual(TlsProtocolSelection.Modern, options.Protocols);
		Assert.IsNull(options.RootCertificates);
		Assert.IsNull(options.PinnedFingerprints);
		Assert.IsFalse(options.RequirePinned);
	}

	[TestMethod]
	public void The_handshake_is_given_the_options_of_the_probe_and_offers_http_1_1_only()
	{
		X509Certificate2 root = TlsTestCertificates.SharedAuthority();
		string pin = TlsCertificateFingerprint.Compute(root.RawData);
		HttpProbeOptions options = new()
		{
			ResolveTimeout = TimeSpan.FromSeconds(11),
			ConnectTimeout = TimeSpan.FromSeconds(12),
			HandshakeTimeout = TimeSpan.FromSeconds(13),
			TotalTimeout = TimeSpan.FromSeconds(14),
			MaxAddresses = 3,
			Protocols = TlsProtocolSelection.Tls12,
			RootCertificates = [root],
			PinnedFingerprints = [pin],
			RequirePinned = true,
		};

		TlsInspectionOptions tls = options.TlsOptions("name.example");

		Assert.AreEqual("name.example", tls.ServerName);
		Assert.AreEqual(TimeSpan.FromSeconds(11), tls.ResolveTimeout);
		Assert.AreEqual(TimeSpan.FromSeconds(12), tls.ConnectTimeout);
		Assert.AreEqual(TimeSpan.FromSeconds(13), tls.HandshakeTimeout);
		Assert.AreEqual(TimeSpan.FromSeconds(14), tls.TotalTimeout);
		Assert.AreEqual(3, tls.MaxAddresses);
		Assert.AreEqual(TlsProtocolSelection.Tls12, tls.Protocols);
		Assert.IsNotNull(tls.RootCertificates);
		Assert.AreSame(root, tls.RootCertificates.Single());
		Assert.IsNotNull(tls.PinnedFingerprints);
		Assert.AreEqual(pin, tls.PinnedFingerprints.Single());
		Assert.IsTrue(tls.RequirePinned);
		CollectionAssert.AreEqual(new[] { "http/1.1" }, tls.ApplicationProtocols.ToArray());
	}

	[TestMethod]
	public async Task The_options_that_are_out_of_range_are_refused_before_anything_is_done()
	{
		await using HttpTestServer server = new(HttpTestReply.Ok());

		HttpProbeOptions[] bad =
		[
			new() { ResolveTimeout = TimeSpan.Zero },
			new() { ResolveTimeout = TimeSpan.FromMinutes(5) + TimeSpan.FromTicks(1) },
			new() { ConnectTimeout = TimeSpan.FromSeconds(-1) },
			new() { HandshakeTimeout = TimeSpan.Zero },
			new() { TotalTimeout = TimeSpan.FromMinutes(6) },
			new() { MaxAddresses = 0 },
			new() { MaxAddresses = 33 },
			new() { MaxRedirects = -1 },
			new() { MaxRedirects = 21 },
			new() { MaxResponseBodyBytes = 0 },
			new() { MaxResponseBodyBytes = (1 << 20) + 1 },
			new() { Protocols = (TlsProtocolSelection)99 },
			new() { ServerName = "two words" },
			new() { ServerName = "host:80" },
			new() { PinnedFingerprints = ["not a fingerprint"] },
		];

		foreach (HttpProbeOptions options in bad)
			_ = await Assert.ThrowsAsync<ArgumentException>(async () => await new HttpProbe().ProbeAsync(Request($"http://127.0.0.1:{server.Port}/"), options, TestContext.CancellationToken));

		Assert.AreEqual(0, server.Accepted);
	}

	[TestMethod]
	public async Task The_options_at_their_limits_are_accepted()
	{
		await using HttpTestServer server = new(HttpTestReply.Ok("fine"));

		HttpProbeOptions[] good =
		[
			new() { ResolveTimeout = TimeSpan.FromTicks(1) },
			new() { TotalTimeout = TimeSpan.FromMinutes(5) },
			new() { MaxAddresses = 1 },
			new() { MaxAddresses = 32 },
			new() { MaxRedirects = 0 },
			new() { MaxRedirects = 20 },
			new() { MaxResponseBodyBytes = 1 },
			new() { MaxResponseBodyBytes = 1 << 20 },
		];

		foreach (HttpProbeOptions options in good)
			Assert.AreEqual(HttpProbeOutcome.Completed, (await RunAsync(server, options: options)).Outcome);
	}

	[TestMethod]
	public async Task A_probe_without_a_request_is_an_error()
	{
		_ = await Assert.ThrowsAsync<ArgumentNullException>(async () => await new HttpProbe().ProbeAsync(null!, cancellationToken: TestContext.CancellationToken));
	}
}

/// <summary>A stream that cancels a source when it is disposed, which is when the request that used it has ended; it passes on what it is given.</summary>
internal sealed class CancelOnDisposeStream(Stream inner, CancellationTokenSource cancel) : Stream
{
	public override bool CanRead => inner.CanRead;

	public override bool CanSeek => false;

	public override bool CanWrite => inner.CanWrite;

	public override long Length => throw new NotSupportedException();

	public override long Position
	{
		get => throw new NotSupportedException();
		set => throw new NotSupportedException();
	}

	public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
		=> inner.ReadAsync(buffer, cancellationToken);

	public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
		=> inner.WriteAsync(buffer, cancellationToken);

	public override Task FlushAsync(CancellationToken cancellationToken)
		=> inner.FlushAsync(cancellationToken);

	public override int Read(byte[] buffer, int offset, int count)
		=> throw new NotSupportedException();

	public override void Write(byte[] buffer, int offset, int count)
		=> throw new NotSupportedException();

	public override void Flush()
	{
	}

	public override long Seek(long offset, SeekOrigin origin)
		=> throw new NotSupportedException();

	public override void SetLength(long value)
		=> throw new NotSupportedException();

	protected override void Dispose(bool disposing)
	{
		if (disposing)
		{
			cancel.Cancel();
			inner.Dispose();
		}

		base.Dispose(disposing);
	}
}

/// <summary>A stream that keeps what is written until it is flushed, as a buffered connection does, and then hands it to a test; its reads give what it was given.</summary>
internal sealed class FlushOnlyWriteStream(Stream reads, Action<byte[]> delivered) : Stream
{
	private readonly MemoryStream _held = new();

	public override bool CanRead => true;

	public override bool CanSeek => false;

	public override bool CanWrite => true;

	public override long Length => throw new NotSupportedException();

	public override long Position
	{
		get => throw new NotSupportedException();
		set => throw new NotSupportedException();
	}

	public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
		=> reads.ReadAsync(buffer, cancellationToken);

	public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
	{
		_held.Write(buffer.Span);

		return ValueTask.CompletedTask;
	}

	public override Task FlushAsync(CancellationToken cancellationToken)
	{
		delivered(_held.ToArray());
		_held.SetLength(0);

		return Task.CompletedTask;
	}

	public override int Read(byte[] buffer, int offset, int count)
		=> throw new NotSupportedException();

	public override void Write(byte[] buffer, int offset, int count)
		=> throw new NotSupportedException();

	public override void Flush()
	{
	}

	public override long Seek(long offset, SeekOrigin origin)
		=> throw new NotSupportedException();

	public override void SetLength(long value)
		=> throw new NotSupportedException();

	protected override void Dispose(bool disposing)
	{
		if (disposing)
		{
			_held.Dispose();
			reads.Dispose();
		}

		base.Dispose(disposing);
	}
}

/// <summary>A stream whose writes fail (or never finish), as a connection does that the server has closed, and whose reads give what it was given.</summary>
internal sealed class BrokenWriteStream(Stream reads, Exception? failure) : Stream
{
	public override bool CanRead => true;

	public override bool CanSeek => false;

	public override bool CanWrite => true;

	public override long Length => throw new NotSupportedException();

	public override long Position
	{
		get => throw new NotSupportedException();
		set => throw new NotSupportedException();
	}

	public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
		=> reads.ReadAsync(buffer, cancellationToken);

	public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
	{
		if (failure is not null)
			throw failure;

		await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
	}

	public override int Read(byte[] buffer, int offset, int count)
		=> throw new NotSupportedException();

	public override void Write(byte[] buffer, int offset, int count)
		=> throw new NotSupportedException();

	public override void Flush()
	{
	}

	public override long Seek(long offset, SeekOrigin origin)
		=> throw new NotSupportedException();

	public override void SetLength(long value)
		=> throw new NotSupportedException();

	protected override void Dispose(bool disposing)
	{
		if (disposing)
			reads.Dispose();

		base.Dispose(disposing);
	}
}
