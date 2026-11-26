// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Globalization;
using System.Text;
using FilenQ.NetworkTools.Http;
using FilenQ.TestSupport;

namespace FilenQ.NetworkTools.Tests;

/// <summary>
/// The probe against implementations that it does not share code or assumptions with: the HTTP server of Python's standard library, which says how it parsed each request, and <c>curl</c>, which is
/// asked the same questions (the answer to a request, the requests that a redirect leads to). A mistake that the probe and its own test server make in the same way is found here.
/// </summary>
[TestClass]
public sealed class HttpOracleTests
{
	public TestContext TestContext { get; set; } = null!;

	private static HttpProbeRequest Request(string url, string? method = null, IEnumerable<HttpHeader>? headers = null, byte[]? body = null)
		=> HttpProbeRequest.Create(url, method, headers, body is null ? default : body);

	private static Task<HttpOracleFixture> StartAsync(string protocol = "1.1")
		=> Integration.RequireAsync(() => HttpOracleFixture.StartAsync(protocol));

	private static string Curl()
		=> Integration.Require(static () => ToolLocator.Curl);

	/// <summary>Runs curl against the server and returns what it dumped: the headers of the last answer, and the body.</summary>
	private static async Task<(int Status, string Reason, IReadOnlyList<(string Name, string Value)> Headers, byte[] Body)> CurlAnswerAsync(string url, IEnumerable<string>? extra = null)
	{
		using TempDirectory directory = new("filenq-curl");

		string headers = directory.Combine("headers.txt");
		string body = directory.Combine("body.bin");

		_ = await ManagedProcess.RunAsync(Curl(), ["--silent", "--show-error", "--http1.1", "--max-time", "20", "--dump-header", headers, "--output", body, .. extra ?? [], url], TimeSpan.FromSeconds(40)).ConfigureAwait(false);

		string[] blocks = (await File.ReadAllTextAsync(headers).ConfigureAwait(false)).Split("\r\n\r\n", StringSplitOptions.RemoveEmptyEntries);
		string[] lines = blocks[^1].Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
		string[] status = lines[0].Split(' ', 3);

		List<(string, string)> fields = [];

		foreach (string line in lines.Skip(1))
		{
			int colon = line.IndexOf(':', StringComparison.Ordinal);

			fields.Add((line[..colon], line[(colon + 1)..].Trim()));
		}

		return (int.Parse(status[1], CultureInfo.InvariantCulture), status.Length > 2 ? status[2] : string.Empty, fields, await File.ReadAllBytesAsync(body).ConfigureAwait(false));
	}

	private static string Hex(IEnumerable<byte> bytes)
		=> string.Join(' ', bytes.Select(static b => b.ToString("x2", CultureInfo.InvariantCulture)));

	// ---- what the probe writes, as Python parsed it -------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public async Task Python_parses_a_get_request_as_the_probe_means_it()
	{
		await using HttpOracleFixture server = await StartAsync();

		HttpProbeResult result = await new HttpProbe().ProbeAsync(Request(server.Url("/echo?q=caf\u00e9&x=a%20b&y=1+2#fragment"), headers: [new HttpHeader("X-Trace-Id", "a b  c"), new HttpHeader("Cookie", "a=1; b=\"2\"")]), cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(HttpProbeOutcome.Completed, result.Outcome);
		Assert.AreEqual(200, result.Final.Response!.StatusCode);

		OracleRequest seen = HttpOracleFixture.ParseEcho(result.Final.Response.Body.Text!);

		Assert.AreEqual("GET", seen.Method);
		Assert.AreEqual("/echo?q=caf%C3%A9&x=a%20b&y=1+2", seen.Target);
		Assert.AreEqual("HTTP/1.1", seen.Version);
		CollectionAssert.AreEqual(
			new[] { ("Host", $"127.0.0.1:{server.Port}"), ("X-Trace-Id", "a b  c"), ("Cookie", "a=1; b=\"2\""), ("User-Agent", "FilenQ-Probe/1"), ("Accept", "*/*"), ("Accept-Encoding", "identity"), ("Connection", "close") },
			seen.Headers.ToArray());
		Assert.IsEmpty(seen.Body);
	}

	[TestMethod]
	public async Task Python_reads_the_bytes_of_a_body_that_the_probe_sends_whatever_they_are()
	{
		await using HttpOracleFixture server = await StartAsync();

		// Carriage returns, line feeds, a NUL and bytes that are not UTF-8: a body is bytes.
		byte[] body = [0x00, 0x0D, 0x0A, 0x0D, 0x0A, 0xFF, 0xFE, (byte)'a', 0x80, 0x0A];

		HttpProbeResult result = await new HttpProbe().ProbeAsync(Request(server.Url("/echo"), "POST", [new HttpHeader("Content-Type", "application/octet-stream")], body), cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(HttpProbeOutcome.Completed, result.Outcome);

		OracleRequest seen = HttpOracleFixture.ParseEcho(result.Final.Response!.Body.Text!);

		Assert.AreEqual("POST", seen.Method);
		Assert.AreEqual(Hex(body), Hex(seen.Body));
		CollectionAssert.AreEqual(
			new[] { ("Host", $"127.0.0.1:{server.Port}"), ("Content-Type", "application/octet-stream"), ("User-Agent", "FilenQ-Probe/1"), ("Accept", "*/*"), ("Accept-Encoding", "identity"), ("Connection", "close"), ("Content-Length", "10") },
			seen.Headers.ToArray());
	}

	[TestMethod]
	[DataRow("POST")]
	[DataRow("PUT")]
	[DataRow("PATCH")]
	[DataRow("DELETE")]
	[DataRow("OPTIONS")]
	public async Task Python_sees_the_method_that_the_probe_names(string method)
	{
		await using HttpOracleFixture server = await StartAsync();

		bool hasBody = method is not "OPTIONS";

		HttpProbeResult result = await new HttpProbe().ProbeAsync(Request(server.Url("/echo"), method, body: hasBody ? "payload"u8.ToArray() : null), cancellationToken: TestContext.CancellationToken);

		Assert.AreEqual(HttpProbeOutcome.Completed, result.Outcome);

		OracleRequest seen = HttpOracleFixture.ParseEcho(result.Final.Response!.Body.Text!);

		Assert.AreEqual(method, seen.Method);
		Assert.AreEqual(hasBody ? "payload" : string.Empty, Encoding.UTF8.GetString(seen.Body));
		Assert.AreEqual(hasBody ? "7" : null, seen.Header("Content-Length"));
	}

	[TestMethod]
	public async Task Python_sees_a_host_header_that_the_caller_gives_and_the_probe_connects_to_the_address_of_the_url()
	{
		await using HttpOracleFixture server = await StartAsync();

		HttpProbeResult result = await new HttpProbe().ProbeAsync(Request(server.Url("/echo"), headers: [new HttpHeader("Host", "virtual.example")]), cancellationToken: TestContext.CancellationToken);

		OracleRequest seen = HttpOracleFixture.ParseEcho(result.Final.Response!.Body.Text!);

		Assert.AreEqual("virtual.example", seen.Header("Host"));
		Assert.AreEqual(1, seen.Headers.Count(static h => string.Equals(h.Name, "Host", StringComparison.OrdinalIgnoreCase)));
	}

	[TestMethod]
	public async Task The_requests_of_the_probe_are_the_only_ones_that_the_server_logs()
	{
		await using HttpOracleFixture server = await StartAsync();

		_ = await new HttpProbe().ProbeAsync(Request(server.Url("/hello.txt")), cancellationToken: TestContext.CancellationToken);
		_ = await new HttpProbe().ProbeAsync(Request(server.Url("/docs/")), cancellationToken: TestContext.CancellationToken);

		IReadOnlyList<OracleRequest> log = await server.ReadLogAsync(TestContext.CancellationToken);

		CollectionAssert.AreEqual(new[] { "GET /hello.txt", "GET /docs/" }, log.Select(static r => $"{r.Method} {r.Target}").ToArray());
	}

	// ---- what a server answers, as curl read it -----------------------------------------------------------------------------------------------------------------

	[TestMethod]
	[DataRow("1.1", "/hello.txt")]
	[DataRow("1.0", "/hello.txt")]
	[DataRow("1.1", "/docs/")]
	[DataRow("1.0", "/docs/")]
	[DataRow("1.1", "/missing.txt")]
	[DataRow("1.0", "/missing.txt")]
	[DataRow("1.1", "/status/503")]
	[DataRow("1.1", "/chunked")]
	public async Task The_probe_and_curl_read_the_same_answer(string protocol, string path)
	{
		await using HttpOracleFixture server = await StartAsync(protocol);

		HttpProbeResult result = await new HttpProbe().ProbeAsync(Request(server.Url(path)), cancellationToken: TestContext.CancellationToken);
		(int status, string reason, IReadOnlyList<(string Name, string Value)> headers, byte[] body) = await CurlAnswerAsync(server.Url(path));

		Assert.AreEqual(HttpProbeOutcome.Completed, result.Outcome);

		HttpResponse response = result.Final.Response!;

		Assert.AreEqual(status, response.StatusCode);
		Assert.AreEqual(reason, response.ReasonPhrase);
		Assert.AreEqual($"HTTP/{protocol}", response.Version);
		CollectionAssert.AreEqual(
			headers.Where(static h => !string.Equals(h.Name, "Date", StringComparison.OrdinalIgnoreCase)).ToArray(),
			response.Headers.Where(static h => !string.Equals(h.Name, "Date", StringComparison.OrdinalIgnoreCase)).Select(static h => (h.Name, h.Value)).ToArray());
		Assert.AreEqual(body.Length, response.Body.BytesRead);
		Assert.AreEqual(Encoding.UTF8.GetString(body), response.Body.Text);
		Assert.IsTrue(response.Body.Complete);
	}

	[TestMethod]
	[DataRow("1.1")]
	[DataRow("1.0")]
	public async Task The_probe_and_curl_read_the_same_bytes_of_a_file_that_is_not_text(string protocol)
	{
		await using HttpOracleFixture server = await StartAsync(protocol);

		HttpProbeResult result = await new HttpProbe().ProbeAsync(Request(server.Url("/binary.bin")), cancellationToken: TestContext.CancellationToken);
		(_, _, _, byte[] body) = await CurlAnswerAsync(server.Url("/binary.bin"));

		HttpBody shown = result.Final.Response!.Body;

		Assert.AreEqual(256, body.Length);
		Assert.AreEqual(256, shown.BytesRead);
		Assert.AreEqual(256L, shown.Length);
		Assert.IsFalse(shown.IsText);
		Assert.AreEqual(Hex(body.Take(HttpProbe.MaxHexBytes)), shown.FirstBytes);
	}

	[TestMethod]
	public async Task The_probe_and_curl_read_the_same_answer_to_a_head_request()
	{
		await using HttpOracleFixture server = await StartAsync();

		HttpProbeResult result = await new HttpProbe().ProbeAsync(Request(server.Url("/hello.txt"), "HEAD"), cancellationToken: TestContext.CancellationToken);
		(int status, _, IReadOnlyList<(string Name, string Value)> headers, _) = await CurlAnswerAsync(server.Url("/hello.txt"), ["--head"]);

		HttpResponse response = result.Final.Response!;

		Assert.AreEqual(status, response.StatusCode);
		CollectionAssert.AreEqual(
			headers.Where(static h => !string.Equals(h.Name, "Date", StringComparison.OrdinalIgnoreCase)).ToArray(),
			response.Headers.Where(static h => !string.Equals(h.Name, "Date", StringComparison.OrdinalIgnoreCase)).Select(static h => (h.Name, h.Value)).ToArray());
		Assert.AreEqual(0, response.Body.BytesRead);
		Assert.AreEqual(HttpBodyFraming.None, response.Body.Framing);
		Assert.AreEqual("23", response.Headers.Single(static h => string.Equals(h.Name, "Content-Length", StringComparison.OrdinalIgnoreCase)).Value);
	}

	[TestMethod]
	public async Task A_chunked_answer_of_python_is_framed_as_chunked_and_read_whole()
	{
		await using HttpOracleFixture server = await StartAsync();

		HttpBody body = (await new HttpProbe().ProbeAsync(Request(server.Url("/chunked")), cancellationToken: TestContext.CancellationToken)).Final.Response!.Body;

		Assert.AreEqual(HttpBodyFraming.Chunked, body.Framing);
		Assert.AreEqual("Hello, chunked world", body.Text);
		Assert.AreEqual(20L, body.Length);
	}

	[TestMethod]
	public async Task A_server_that_answers_http_1_0_ends_a_body_that_has_a_length_with_the_length_and_the_connection_after_it()
	{
		await using HttpOracleFixture server = await StartAsync("1.0");

		HttpResponse response = (await new HttpProbe().ProbeAsync(Request(server.Url("/hello.txt")), cancellationToken: TestContext.CancellationToken)).Final.Response!;

		Assert.AreEqual("HTTP/1.0", response.Version);
		Assert.AreEqual(HttpBodyFraming.ContentLength, response.Body.Framing);
		Assert.AreEqual("Hello from the oracle.\n", response.Body.Text);
	}

	// ---- redirects, as curl follows them ------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	[DataRow("GET", 301)]
	[DataRow("GET", 302)]
	[DataRow("GET", 303)]
	[DataRow("GET", 307)]
	[DataRow("GET", 308)]
	[DataRow("HEAD", 301)]
	[DataRow("HEAD", 302)]
	[DataRow("HEAD", 303)]
	[DataRow("HEAD", 307)]
	[DataRow("HEAD", 308)]
	[DataRow("POST", 301)]
	[DataRow("POST", 302)]
	[DataRow("POST", 303)]
	[DataRow("POST", 307)]
	[DataRow("POST", 308)]
	public async Task The_probe_makes_the_same_requests_as_curl_through_a_redirect(string method, int status)
	{
		await using HttpOracleFixture server = await StartAsync();

		string url = server.Url($"/redirect?status={status.ToString(CultureInfo.InvariantCulture)}&to=/echo");
		string[] curlArguments = method switch
		{
			"HEAD" => ["--head", "--location"],
			"POST" => ["--location", "--data", "x=1"],
			_ => ["--location"],
		};

		await server.ResetLogAsync(TestContext.CancellationToken);
		_ = await CurlAnswerAsync(url, curlArguments);

		IReadOnlyList<OracleRequest> byCurl = await server.ReadLogAsync(TestContext.CancellationToken);

		await server.ResetLogAsync(TestContext.CancellationToken);

		HttpProbeResult result = await new HttpProbe().ProbeAsync(Request(url, method, body: method is "POST" ? "x=1"u8.ToArray() : null), cancellationToken: TestContext.CancellationToken);

		IReadOnlyList<OracleRequest> byProbe = await server.ReadLogAsync(TestContext.CancellationToken);

		Assert.AreEqual(HttpProbeOutcome.Completed, result.Outcome);
		Assert.HasCount(2, byCurl);
		CollectionAssert.AreEqual(
			byCurl.Select(static r => $"{r.Method} {r.Target} [{Hex(r.Body)}]").ToArray(),
			byProbe.Select(static r => $"{r.Method} {r.Target} [{Hex(r.Body)}]").ToArray());
		Assert.HasCount(2, result.Hops);
	}

	[TestMethod]
	public async Task A_directory_without_its_slash_is_redirected_to_the_one_with_it_by_the_server_and_followed_as_curl_does()
	{
		await using HttpOracleFixture server = await StartAsync();

		HttpProbeResult result = await new HttpProbe().ProbeAsync(Request(server.Url("/docs")), cancellationToken: TestContext.CancellationToken);
		(int status, _, _, byte[] body) = await CurlAnswerAsync(server.Url("/docs"), ["--location"]);

		Assert.AreEqual(HttpProbeOutcome.Completed, result.Outcome);
		Assert.HasCount(2, result.Hops);
		Assert.AreEqual(new HttpRedirect(HttpRedirectDecision.Followed, server.Url("/docs/")), result.Hops[0].Redirect);
		Assert.AreEqual(status, result.Final.Response!.StatusCode);
		Assert.AreEqual(Encoding.UTF8.GetString(body), result.Final.Response.Body.Text);
	}

	[TestMethod]
	public async Task The_status_codes_that_python_answers_with_are_shown_as_they_are()
	{
		await using HttpOracleFixture server = await StartAsync();

		foreach (int status in new[] { 200, 204, 301, 400, 404, 418, 500, 503 })
		{
			HttpProbeResult result = await new HttpProbe().ProbeAsync(Request(server.Url($"/status/{status.ToString(CultureInfo.InvariantCulture)}")), new HttpProbeOptions { MaxRedirects = 0 }, TestContext.CancellationToken);

			Assert.AreEqual(HttpProbeOutcome.Completed, result.Outcome, $"Status {status}");
			Assert.AreEqual(status, result.Final.Response!.StatusCode);
		}
	}
}
