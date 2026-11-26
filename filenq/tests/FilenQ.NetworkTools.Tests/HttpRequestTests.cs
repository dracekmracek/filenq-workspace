// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.NetworkTools.Http;

namespace FilenQ.NetworkTools.Tests;

/// <summary>The request that a person may make: its headers, its method, its body. What cannot be made cannot reach the wire.</summary>
[TestClass]
public sealed class HttpRequestTests
{
	private static IReadOnlyList<HttpHeader> Normalize(params (string Name, string Value)[] headers)
	{
		Assert.IsTrue(HttpFields.TryNormalize(headers.Select(static h => new HttpHeader(h.Name, h.Value)), out IReadOnlyList<HttpHeader> normalized, out string? problem), problem);

		return normalized;
	}

	private static string Refused(params (string Name, string Value)[] headers)
	{
		Assert.IsFalse(HttpFields.TryNormalize(headers.Select(static h => new HttpHeader(h.Name, h.Value)), out _, out string? problem));

		return problem;
	}

	// ---- header names -------------------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	[DataRow("X-Custom")]
	[DataRow("x_custom_1")]
	[DataRow("Accept")]
	[DataRow("A")]
	[DataRow("!#$%&'*+-.^_`|~09azAZ")]
	public void A_name_is_a_token(string name)
	{
		Assert.IsTrue(HttpFields.IsToken(name));
		Assert.AreEqual(name, Normalize((name, "v"))[0].Name);
	}

	[TestMethod]
	[DataRow("")]
	[DataRow("A B")]
	[DataRow("A:")]
	[DataRow("A\n")]
	[DataRow("A\r")]
	[DataRow("A\0")]
	[DataRow(" A")]
	[DataRow("A\t")]
	[DataRow("\u00c4")]
	[DataRow("A(")]
	[DataRow("A)")]
	[DataRow("A,")]
	[DataRow("A/")]
	[DataRow("A;")]
	[DataRow("A<")]
	[DataRow("A=")]
	[DataRow("A>")]
	[DataRow("A?")]
	[DataRow("A@")]
	[DataRow("A[")]
	[DataRow("A\\")]
	[DataRow("A]")]
	[DataRow("A{")]
	[DataRow("A}")]
	[DataRow("A\"")]
	public void A_name_that_is_not_a_token_is_refused(string name)
	{
		Assert.IsFalse(HttpFields.IsToken(name));
		Assert.AreEqual("A header name is 1 to 128 letters, digits and the characters ! # $ % & ' * + - . ^ _ ` | ~ (no spaces and no colon).", Refused((name, "v")));
	}

	[TestMethod]
	public void A_name_is_at_most_128_characters()
	{
		Assert.HasCount(1, Normalize((new string('a', 128), "v")));
		Assert.AreEqual("A header name is 1 to 128 letters, digits and the characters ! # $ % & ' * + - . ^ _ ` | ~ (no spaces and no colon).", Refused((new string('a', 129), "v")));
	}

	// ---- header values ------------------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public void A_value_loses_the_spaces_and_tabs_at_its_ends_and_keeps_those_inside()
	{
		Assert.AreEqual("a  b\tc", Normalize(("X", " \t a  b\tc \t "))[0].Value);
		Assert.AreEqual(string.Empty, Normalize(("X", "  \t "))[0].Value);
	}

	[TestMethod]
	public void Every_printable_ASCII_character_may_be_in_a_value()
	{
		string all = string.Concat(Enumerable.Range(0x20, 0x7f - 0x20).Select(static c => (char)c));

		Assert.AreEqual(all.TrimStart(' '), Normalize(("X", all))[0].Value);
	}

	[TestMethod]
	[DataRow("a\nb")]
	[DataRow("a\rb")]
	[DataRow("a\r\nInjected: yes")]
	[DataRow("a\0b")]
	[DataRow("a\u007fb")]
	[DataRow("a\u001bb")]
	[DataRow("caf\u00e9")]
	[DataRow("\u4e2d")]
	[DataRow("a\u2028b")]
	[DataRow("a\u0085b")]
	[DataRow("a\n")]
	[DataRow("\na")]
	[DataRow("a\r")]
	[DataRow("\ra")]
	[DataRow("a\u000b")]
	[DataRow("\u000ca")]
	[DataRow("a\u00a0")]
	[DataRow("\u00a0a")]
	[DataRow("a\u2003")]
	public void A_value_with_a_line_break_a_control_character_or_a_character_that_is_not_ascii_is_refused(string value)
	{
		Assert.AreEqual("The value of the header X is at most 8192 characters of plain text: printable ASCII, spaces and tabs, no line break.", Refused(("X", value)));
	}

	[TestMethod]
	public void A_value_is_at_most_8192_characters()
	{
		Assert.HasCount(1, Normalize(("X", new string('v', 8192))));
		Assert.StartsWith("The value of the header X is at most 8192", Refused(("X", new string('v', 8193))));
	}

	[TestMethod]
	public void The_limit_of_a_value_is_counted_after_its_ends_are_trimmed()
	{
		Assert.AreEqual(8192, Normalize(("X", " " + new string('v', 8192) + " "))[0].Value.Length);
	}

	// ---- the headers that the probe writes itself ---------------------------------------------------------------------------------------------------------------

	[TestMethod]
	[DataRow("Content-Length")]
	[DataRow("content-length")]
	[DataRow("Transfer-Encoding")]
	[DataRow("CONNECTION")]
	[DataRow("Upgrade")]
	[DataRow("Expect")]
	[DataRow("TE")]
	[DataRow("Trailer")]
	[DataRow("Keep-Alive")]
	[DataRow("Proxy-Connection")]
	[DataRow("HTTP2-Settings")]
	public void A_header_that_frames_the_message_or_keeps_the_connection_is_the_probes_to_set(string name)
	{
		Assert.IsTrue(HttpFields.IsManaged(name));
		Assert.AreEqual($"The header {name} is set by the probe and cannot be given.", Refused((name, "x")));
	}

	[TestMethod]
	[DataRow("Authorization")]
	[DataRow("Cookie")]
	[DataRow("User-Agent")]
	[DataRow("Accept-Encoding")]
	[DataRow("Content-Type")]
	[DataRow("Host")]
	[DataRow("X-Api-Key")]
	[DataRow("Range")]
	[DataRow("If-None-Match")]
	public void Other_headers_may_be_given(string name)
	{
		Assert.IsFalse(HttpFields.IsManaged(name));
		Assert.HasCount(1, Normalize((name, name.Equals("Host", StringComparison.Ordinal) ? "example.com" : "x")));
	}

	// ---- Host ---------------------------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	[DataRow("example.com")]
	[DataRow("example.com:8080")]
	[DataRow("127.0.0.1")]
	[DataRow("127.0.0.1:81")]
	[DataRow("[::1]")]
	[DataRow("[::1]:8080")]
	[DataRow(" example.com ")]
	public void A_host_header_is_a_name_or_an_address_with_an_optional_port(string value)
	{
		Assert.HasCount(1, Normalize(("Host", value)));
		Assert.HasCount(1, Normalize(("host", value)));
	}

	[TestMethod]
	[DataRow("")]
	[DataRow("a/b")]
	[DataRow("user@example.com")]
	[DataRow("a b")]
	[DataRow("example.com:99999")]
	[DataRow("example.com:")]
	[DataRow("http://example.com")]
	[DataRow("example.com/")]
	[DataRow("example.com?x")]
	[DataRow("127.1")]
	public void Anything_else_in_a_host_header_is_refused(string value)
	{
		Assert.AreEqual("The Host header is given once, and is a host name or an address, with a port if there is one.", Refused(("Host", value)));
	}

	[TestMethod]
	public void A_host_header_is_given_once_whatever_its_case()
	{
		Assert.AreEqual("The Host header is given once, and is a host name or an address, with a port if there is one.", Refused(("Host", "a.example"), ("host", "b.example")));
		Assert.AreEqual("The Host header is given once, and is a host name or an address, with a port if there is one.", Refused(("HOST", "a.example"), ("Host", "a.example")));
	}

	// ---- how many ----------------------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	public void A_request_carries_at_most_64_headers()
	{
		(string, string)[] sixtyFour = [.. Enumerable.Range(0, 64).Select(static i => ($"X-{i}", "v"))];

		Assert.HasCount(64, Normalize(sixtyFour));
		Assert.AreEqual("A request carries at most 64 headers of 32 KiB in all.", Refused([.. sixtyFour, ("X-64", "v")]));
	}

	[TestMethod]
	public void The_headers_of_a_request_take_at_most_32_KiB()
	{
		string big = new('v', 8000);

		// Each header counts its name, its value and the four characters of the colon, the space and the line break: 1 + 8000 + 4.
		Assert.HasCount(4, Normalize(("A", big), ("B", big), ("C", big), ("D", big)));
		Assert.AreEqual("A request carries at most 64 headers of 32 KiB in all.", Refused(("A", big), ("B", big), ("C", big), ("D", big), ("E", big)));
	}

	[TestMethod]
	public void The_size_that_counts_is_exactly_32768_bytes()
	{
		// 3 headers of 8192 + 1 name + 4 = 8197 bytes, and a fourth that brings the sum to 32768 exactly.
		string value = new('v', 8192);
		int rest = 32768 - (3 * 8197) - 4 - 1;

		Assert.HasCount(4, Normalize(("A", value), ("B", value), ("C", value), ("D", new string('v', rest))));
		Assert.AreEqual("A request carries at most 64 headers of 32 KiB in all.", Refused(("A", value), ("B", value), ("C", value), ("D", new string('v', rest + 1))));
	}

	[TestMethod]
	public void The_order_of_the_headers_is_kept()
	{
		IReadOnlyList<HttpHeader> normalized = Normalize(("B", "2"), ("A", "1"), ("C", "3"));

		CollectionAssert.AreEqual(new[] { "B", "A", "C" }, normalized.Select(static h => h.Name).ToArray());
	}

	[TestMethod]
	public void No_headers_are_none()
	{
		Assert.IsTrue(HttpFields.TryNormalize(null, out IReadOnlyList<HttpHeader> normalized, out string? problem));
		Assert.IsNull(problem);
		Assert.IsEmpty(normalized);
	}

	[TestMethod]
	public void A_header_without_a_name_or_a_value_is_refused()
	{
		Assert.IsFalse(HttpFields.TryNormalize([new HttpHeader(null!, "v")], out _, out string? withoutName));
		Assert.IsFalse(HttpFields.TryNormalize([new HttpHeader("N", null!)], out _, out string? withoutValue));
		Assert.IsFalse(HttpFields.TryNormalize([null!], out _, out string? withoutHeader));
		Assert.AreEqual("A header has no name or no value.", withoutName);
		Assert.AreEqual("A header has no name or no value.", withoutValue);
		Assert.AreEqual("A header has no name or no value.", withoutHeader);
	}

	// ---- what crosses to another origin, and what the log keeps -------------------------------------------------------------------------------------------------

	[TestMethod]
	[DataRow("Accept", true)]
	[DataRow("accept-language", true)]
	[DataRow("Accept-Encoding", true)]
	[DataRow("ACCEPT-CHARSET", true)]
	[DataRow("Cache-Control", true)]
	[DataRow("Pragma", true)]
	[DataRow("User-Agent", true)]
	[DataRow("Content-Type", true)]
	[DataRow("Authorization", false)]
	[DataRow("Cookie", false)]
	[DataRow("Proxy-Authorization", false)]
	[DataRow("X-Api-Key", false)]
	[DataRow("X-Auth-Token", false)]
	[DataRow("Host", false)]
	[DataRow("Referer", false)]
	[DataRow("Origin", false)]
	[DataRow("If-None-Match", false)]
	[DataRow("Range", false)]
	[DataRow("Anything-Else", false)]
	public void Only_what_says_what_the_client_accepts_goes_to_another_origin(string name, bool crosses)
	{
		Assert.AreEqual(crosses, HttpFields.MayCrossOrigin(name));
	}

	// ---- the request as a whole ---------------------------------------------------------------------------------------------------------------------------------

	private static HttpProbeRequest Request(string url, string? method = null, IEnumerable<HttpHeader>? headers = null, byte[]? body = null)
	{
		Assert.IsTrue(HttpProbeRequest.TryCreate(url, method, headers, body, out HttpProbeRequest? request, out string? problem), problem);

		return request;
	}

	private static string Rejected(string? url, string? method = null, IEnumerable<HttpHeader>? headers = null, byte[]? body = null)
	{
		Assert.IsFalse(HttpProbeRequest.TryCreate(url, method, headers, body, out HttpProbeRequest? request, out string? problem), $"{url} was accepted as {request?.Url}");

		return problem;
	}

	[TestMethod]
	public void A_request_without_a_method_is_a_get_and_has_the_address_in_its_one_form()
	{
		HttpProbeRequest request = Request("HTTP://Example.COM:80/a b#frag");

		Assert.AreEqual("GET", request.Method);
		Assert.AreEqual("http://example.com/a%20b", request.Url);
		Assert.IsEmpty(request.Headers);
		Assert.IsTrue(request.Body.IsEmpty);
	}

	[TestMethod]
	[DataRow(null, "GET")]
	[DataRow("", "GET")]
	[DataRow("  ", "GET")]
	[DataRow("get", "GET")]
	[DataRow(" Head ", "HEAD")]
	[DataRow("post", "POST")]
	[DataRow("Put", "PUT")]
	[DataRow("patch", "PATCH")]
	[DataRow("DELETE", "DELETE")]
	[DataRow("options", "OPTIONS")]
	public void The_method_is_written_in_upper_case(string? given, string expected)
	{
		Assert.AreEqual(expected, Request("http://example.com/", given).Method);
	}

	[TestMethod]
	[DataRow("TRACE")]
	[DataRow("CONNECT")]
	[DataRow("FOO")]
	[DataRow("GET /x")]
	[DataRow("GE\nT")]
	[DataRow("G ET")]
	[DataRow("PROPFIND")]
	public void A_method_that_is_not_on_the_list_is_refused(string method)
	{
		Assert.AreEqual("The method must be one of GET, HEAD, POST, PUT, PATCH, DELETE and OPTIONS.", Rejected("http://example.com/", method));
	}

	[TestMethod]
	[DataRow("GET")]
	[DataRow("HEAD")]
	[DataRow("OPTIONS")]
	public void A_method_that_has_no_body_is_refused_with_one(string method)
	{
		Assert.AreEqual($"A {method} request has no body.", Rejected("http://example.com/", method, body: [1]));
	}

	[TestMethod]
	[DataRow("POST")]
	[DataRow("PUT")]
	[DataRow("PATCH")]
	[DataRow("DELETE")]
	public void A_method_that_carries_a_body_may_have_one(string method)
	{
		HttpProbeRequest request = Request("http://example.com/", method, body: [1, 2, 3]);

		CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, request.Body.ToArray());
	}

	[TestMethod]
	public void A_body_is_at_most_one_mebibyte()
	{
		Assert.AreEqual(1 << 20, Request("http://example.com/", "POST", body: new byte[1 << 20]).Body.Length);
		Assert.AreEqual("The body of a request is at most 1 MiB.", Rejected("http://example.com/", "POST", body: new byte[(1 << 20) + 1]));
	}

	[TestMethod]
	public void The_request_keeps_a_copy_of_the_body_and_the_caller_cannot_change_it_afterwards()
	{
		byte[] body = [1, 2, 3];
		HttpProbeRequest request = Request("http://example.com/", "POST", body: body);

		body[0] = 9;

		CollectionAssert.AreEqual(new byte[] { 1, 2, 3 }, request.Body.ToArray());
	}

	[TestMethod]
	public void The_problem_of_the_address_is_the_problem_of_the_request()
	{
		Assert.AreEqual("The address is empty.", Rejected(null));
		Assert.AreEqual("The address must start with http:// or https://.", Rejected("ftp://example.com/"));
		Assert.AreEqual("An address with a user name or a password is not accepted: give the credentials in a header.", Rejected("http://u:p@example.com/"));
	}

	[TestMethod]
	public void The_problem_of_a_header_is_the_problem_of_the_request()
	{
		Assert.AreEqual("The header Content-Length is set by the probe and cannot be given.", Rejected("http://example.com/", headers: [new HttpHeader("Content-Length", "1")]));
		Assert.AreEqual("A header name is 1 to 128 letters, digits and the characters ! # $ % & ' * + - . ^ _ ` | ~ (no spaces and no colon).", Rejected("http://example.com/", headers: [new HttpHeader("A B", "1")]));
	}

	[TestMethod]
	public void The_headers_of_a_request_are_the_normalized_ones()
	{
		HttpProbeRequest request = Request("http://example.com/", headers: [new HttpHeader("X-One", "  1  "), new HttpHeader("X-Two", "2")]);

		CollectionAssert.AreEqual(new[] { "X-One=1", "X-Two=2" }, request.Headers.Select(static h => $"{h.Name}={h.Value}").ToArray());
	}

	[TestMethod]
	public void Create_makes_the_request_or_throws_with_the_problem()
	{
		Assert.AreEqual("http://example.com/x", HttpProbeRequest.Create("http://example.com/x").Url);

		ArgumentException ex = Assert.Throws<ArgumentException>(() => HttpProbeRequest.Create("http://u:p@example.com/"));

		StringAssert.StartsWith(ex.Message, "An address with a user name or a password is not accepted");
		Assert.AreEqual("url", ex.ParamName);
	}
}
