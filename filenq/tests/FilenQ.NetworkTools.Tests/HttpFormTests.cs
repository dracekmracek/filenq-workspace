// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using System.Text;
using FilenQ.NetworkTools.Http;
using FilenQ.NetworkTools.Tls;
using FilenQ.NetworkTools.Workbench;

namespace FilenQ.NetworkTools.Tests;

/// <summary>What the boxes of the HTTP tool turn into, and what is refused with a sentence.</summary>
[TestClass]
public sealed class HttpFormTests
{
	private const string Url = "https://example.com/health";

	private static HttpToolRequest Build(HttpForm form)
	{
		Assert.IsTrue(form.TryBuild(out HttpToolRequest? request, out string? problem), problem);

		return request;
	}

	private static string Refused(HttpForm form)
	{
		Assert.IsFalse(form.TryBuild(out HttpToolRequest? request, out string? problem));
		Assert.IsNull(request);
		Assert.IsFalse(string.IsNullOrWhiteSpace(problem));

		return problem;
	}

	[TestMethod]
	public void An_address_alone_is_a_get_with_the_default_limits()
	{
		HttpToolRequest request = Build(new HttpForm(Url));

		Assert.AreEqual(Url, request.Request.Url);
		Assert.AreEqual("GET", request.Request.Method);
		Assert.IsEmpty(request.Request.Headers);
		Assert.IsTrue(request.Request.Body.IsEmpty);
		Assert.AreEqual(5, request.Options.MaxRedirects);
		Assert.AreEqual(TimeSpan.FromSeconds(30), request.Options.TotalTimeout);
		Assert.AreEqual(16 * 1024, request.Options.MaxResponseBodyBytes);
		Assert.IsFalse(request.Options.AllowRedirectsToLocalNetwork);
		Assert.IsNull(request.Options.PinnedFingerprints);
		Assert.IsFalse(request.Options.RequirePinned);
	}

	[TestMethod]
	public void The_address_is_trimmed_and_an_empty_method_is_a_get()
	{
		HttpToolRequest request = Build(new HttpForm("  " + Url + "\r\n", Method: " "));

		Assert.AreEqual(Url, request.Request.Url);
		Assert.AreEqual("GET", request.Request.Method);
	}

	[TestMethod]
	[DataRow("post", "POST")]
	[DataRow(" Head ", "HEAD")]
	[DataRow("OPTIONS", "OPTIONS")]
	public void The_method_is_written_in_capitals(string typed, string expected)
		=> Assert.AreEqual(expected, Build(new HttpForm(Url, Method: typed)).Request.Method);

	[TestMethod]
	public void A_method_that_the_probe_does_not_know_is_refused_with_the_list_of_those_it_knows()
		=> Assert.AreEqual("The method must be one of GET, HEAD, POST, PUT, PATCH, DELETE and OPTIONS.", Refused(new HttpForm(Url, Method: "TRACE")));

	[TestMethod]
	[DataRow("example.com/health")]
	[DataRow("ftp://example.com/")]
	[DataRow("")]
	[DataRow("   ")]
	public void An_address_that_the_probe_cannot_use_is_refused_with_the_sentence_of_the_probe(string text)
	{
		Assert.IsFalse(HttpProbeRequest.TryCreate(text.Trim(), "GET", null, default, out _, out string? expected));
		Assert.AreEqual(expected, Refused(new HttpForm(text)));
	}

	[TestMethod]
	public void Headers_are_read_one_on_each_line_as_a_name_a_colon_and_a_value()
	{
		HttpToolRequest request = Build(new HttpForm(Url, Headers: "Accept: application/json\r\n\r\n  X-Test :  a:b  \nX-Empty:\n"));

		CollectionAssert.AreEqual(
			new[] { new HttpHeader("Accept", "application/json"), new HttpHeader("X-Test", "a:b"), new HttpHeader("X-Empty", string.Empty) },
			request.Request.Headers.ToArray());
	}

	[TestMethod]
	public void A_line_of_spaces_between_headers_is_a_blank_line_and_a_lone_carriage_return_is_a_line_break()
	{
		HttpToolRequest request = Build(new HttpForm(Url, Headers: "A: b\n \t \nC: d\rE: f"));

		CollectionAssert.AreEqual(
			new[] { new HttpHeader("A", "b"), new HttpHeader("C", "d"), new HttpHeader("E", "f") },
			request.Request.Headers.ToArray());
	}

	[TestMethod]
	public void A_header_pasted_from_a_web_page_with_a_no_break_space_after_the_colon_is_read_as_the_person_meant_it()
		=> CollectionAssert.AreEqual(new[] { new HttpHeader("X-A", "v") }, Build(new HttpForm(Url, Headers: "X-A:\u00a0v")).Request.Headers.ToArray());

	[TestMethod]
	[DataRow("Accept: x\nnot a header", 2)]
	[DataRow("no colon", 1)]
	[DataRow("\n\n: value", 3)]
	[DataRow("A: b\r\nC: d\r\nE", 3)]
	public void A_line_of_the_headers_that_is_not_a_name_and_a_value_is_named_by_its_number(string headers, int line)
		=> Assert.AreEqual($"Line {line} of the headers is not in the form Name: value.", Refused(new HttpForm(Url, Headers: headers)));

	[TestMethod]
	public void A_header_that_the_probe_does_not_take_is_refused_with_the_sentence_of_the_probe()
	{
		Assert.IsFalse(HttpProbeRequest.TryCreate(Url, "GET", [new HttpHeader("Bad Name", "x")], default, out _, out string? expected));
		Assert.AreEqual(expected, Refused(new HttpForm(Url, Headers: "Bad Name: x")));
	}

	[TestMethod]
	public void A_body_is_sent_as_UTF_8_with_line_feeds_for_every_kind_of_line_break()
	{
		HttpToolRequest request = Build(new HttpForm(Url, "POST", Body: "a\r\nb\rc\nd \u00e9"));

		Assert.AreEqual("a\nb\nc\nd \u00e9", Encoding.UTF8.GetString(request.Request.Body.Span));
	}

	[TestMethod]
	public void A_body_with_a_method_that_has_none_is_refused_with_the_sentence_of_the_probe()
		=> Assert.AreEqual("A GET request has no body.", Refused(new HttpForm(Url, "GET", Body: "x")));

	[TestMethod]
	public void A_body_of_more_than_a_mebibyte_is_refused()
		=> Assert.AreEqual("The body of a request is at most 1 MiB.", Refused(new HttpForm(Url, "POST", Body: new string('x', HttpProbeRequest.MaxBodyBytes + 1))));

	[TestMethod]
	public void A_body_of_a_mebibyte_is_accepted()
		=> Assert.AreEqual(HttpProbeRequest.MaxBodyBytes, Build(new HttpForm(Url, "POST", Body: new string('x', HttpProbeRequest.MaxBodyBytes))).Request.Body.Length);

	[TestMethod]
	public void A_body_of_characters_that_take_more_bytes_than_a_mebibyte_is_refused_by_the_probe()
		=> Assert.AreEqual("The body of a request is at most 1 MiB.", Refused(new HttpForm(Url, "POST", Body: new string('\u00e9', (HttpProbeRequest.MaxBodyBytes / 2) + 1))));

	[TestMethod]
	public void The_numbers_that_were_typed_are_the_limits_of_the_probe()
	{
		HttpToolRequest request = Build(new HttpForm(Url, MaxRedirects: "0", TimeoutSeconds: "120", BodyKiB: "256"));

		Assert.AreEqual(0, request.Options.MaxRedirects);
		Assert.AreEqual(TimeSpan.FromSeconds(120), request.Options.TotalTimeout);
		Assert.AreEqual(256 * 1024, request.Options.MaxResponseBodyBytes);
	}

	[TestMethod]
	public void The_smallest_limits_are_accepted()
	{
		HttpToolRequest request = Build(new HttpForm(Url, MaxRedirects: "20", TimeoutSeconds: "1", BodyKiB: "1"));

		Assert.AreEqual(20, request.Options.MaxRedirects);
		Assert.AreEqual(TimeSpan.FromSeconds(1), request.Options.TotalTimeout);
		Assert.AreEqual(1024, request.Options.MaxResponseBodyBytes);
	}

	[TestMethod]
	[DataRow("21", "", "", "The number of redirects must be a whole number from 0 to 20.")]
	[DataRow("-1", "", "", "The number of redirects must be a whole number from 0 to 20.")]
	[DataRow("", "0", "", "The time for the request must be a whole number from 1 to 120.")]
	[DataRow("", "121", "", "The time for the request must be a whole number from 1 to 120.")]
	[DataRow("", "", "0", "The size of the body to show must be a whole number from 1 to 256.")]
	[DataRow("", "", "257", "The size of the body to show must be a whole number from 1 to 256.")]
	[DataRow("", "", "16k", "The size of the body to show must be a whole number from 1 to 256.")]
	public void A_number_out_of_its_range_is_refused_with_the_range(string redirects, string seconds, string kibibytes, string expected)
		=> Assert.AreEqual(expected, Refused(new HttpForm(Url, MaxRedirects: redirects, TimeoutSeconds: seconds, BodyKiB: kibibytes)));

	[TestMethod]
	public void A_redirect_into_the_local_network_is_followed_only_when_the_box_is_ticked()
	{
		Assert.IsFalse(Build(new HttpForm(Url)).Options.AllowRedirectsToLocalNetwork);
		Assert.IsTrue(Build(new HttpForm(Url, AllowRedirectsToLocalNetwork: true)).Options.AllowRedirectsToLocalNetwork);
	}

	[TestMethod]
	public void A_pin_makes_the_probe_accept_that_certificate_only()
	{
		string pin = TlsCertificateFingerprint.Prefix + new string('Z', 43);

		HttpToolRequest request = Build(new HttpForm(Url, Pin: pin));

		CollectionAssert.AreEqual(new[] { pin }, request.Options.PinnedFingerprints!.ToArray());
		Assert.IsTrue(request.Options.RequirePinned);
	}

	[TestMethod]
	public void Text_that_is_not_a_pin_is_refused()
		=> Assert.AreEqual("\"nonsense\" is not a pin. A pin is SHA256: and 43 characters, as the TLS tool shows it.", Refused(new HttpForm(Url, Pin: "nonsense")));

	[TestMethod]
	public void The_headers_are_read_before_the_numbers_and_the_numbers_before_the_address()
	{
		Assert.AreEqual("Line 1 of the headers is not in the form Name: value.", Refused(new HttpForm("nonsense", Headers: "x", MaxRedirects: "99")));
		Assert.AreEqual("The number of redirects must be a whole number from 0 to 20.", Refused(new HttpForm("nonsense", MaxRedirects: "99")));
	}
}
