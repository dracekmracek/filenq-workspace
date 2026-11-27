// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.NetworkTools.Http;

namespace FilenQ.NetworkTools.Tests;

[TestClass]
public sealed class HttpUrlTests
{
	private static HttpUrl Parse(string text)
	{
		Assert.IsTrue(HttpUrl.TryParse(text, out HttpUrl? url, out string? problem), $"{text}: {problem}");

		return url;
	}

	private static string Problem(string? text)
	{
		Assert.IsFalse(HttpUrl.TryParse(text, out HttpUrl? url, out string? problem), $"{text} was accepted as {url?.Text}");

		return problem;
	}

	// ---- reading an address -------------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	[DataRow("http://example.com", false, "example.com", 80, "/", "http://example.com/")]
	[DataRow("https://example.com/", true, "example.com", 443, "/", "https://example.com/")]
	[DataRow("HTTPS://Example.COM:8443/a/b?x=1#frag", true, "example.com", 8443, "/a/b?x=1", "https://example.com:8443/a/b?x=1")]
	[DataRow("  http://example.com/a  ", false, "example.com", 80, "/a", "http://example.com/a")]
	[DataRow("https://example.com:443/", true, "example.com", 443, "/", "https://example.com/")]
	[DataRow("http://example.com:443/", false, "example.com", 443, "/", "http://example.com:443/")]
	[DataRow("https://example.com:80/", true, "example.com", 80, "/", "https://example.com:80/")]
	[DataRow("http://example.com?x=1", false, "example.com", 80, "/?x=1", "http://example.com/?x=1")]
	[DataRow("http://example.com#top", false, "example.com", 80, "/", "http://example.com/")]
	[DataRow("http://example.com/p?q=1#a#b", false, "example.com", 80, "/p?q=1", "http://example.com/p?q=1")]
	[DataRow("http://127.0.0.1:8080/x", false, "127.0.0.1", 8080, "/x", "http://127.0.0.1:8080/x")]
	[DataRow("http://[::1]:8080/p", false, "::1", 8080, "/p", "http://[::1]:8080/p")]
	[DataRow("https://[2001:db8::1]/p", true, "2001:db8::1", 443, "/p", "https://[2001:db8::1]/p")]
	[DataRow("http://example.com./a", false, "example.com", 80, "/a", "http://example.com/a")]
	public void An_address_is_read_into_its_scheme_host_port_path_and_query(string text, bool https, string host, int port, string pathAndQuery, string written)
	{
		HttpUrl url = Parse(text);

		Assert.AreEqual(https, url.IsHttps);
		Assert.AreEqual(host, url.Target.Host);
		Assert.AreEqual(port, url.Target.Port);
		Assert.AreEqual(pathAndQuery, url.PathAndQuery);
		Assert.AreEqual(written, url.Text);
		Assert.AreEqual(https ? "https" : "http", url.Scheme);
		Assert.AreEqual(https ? 443 : 80, url.DefaultPort);
	}

	[TestMethod]
	public void The_authority_leaves_out_the_default_port_and_brackets_an_ipv6_address()
	{
		Assert.AreEqual("example.com", Parse("http://example.com:80/").Authority);
		Assert.AreEqual("example.com:81", Parse("http://example.com:81/").Authority);
		Assert.AreEqual("example.com", Parse("https://example.com:443/").Authority);
		Assert.AreEqual("example.com:443", Parse("http://example.com:443/").Authority);
		Assert.AreEqual("[::1]", Parse("http://[::1]/").Authority);
		Assert.AreEqual("[::1]:81", Parse("http://[::1]:81/").Authority);
		Assert.AreEqual("[::1]", Parse("http://[::1]/").HostText);
		Assert.AreEqual("example.com", Parse("http://example.com/").HostText);
		Assert.AreEqual("127.0.0.1", Parse("http://127.0.0.1/").HostText);
	}

	[TestMethod]
	[DataRow("http://example.com/a b", "/a%20b")]
	[DataRow("http://example.com/\u00fc", "/%C3%BC")]
	[DataRow("http://example.com/\U0001F600", "/%F0%9F%98%80")]
	[DataRow("http://example.com/a?q=b c&d=\u00e9", "/a?q=b%20c&d=%C3%A9")]
	[DataRow("http://example.com/%41%zz", "/%41%zz")]
	[DataRow("http://example.com/a\"b<c>d", "/a%22b%3Cc%3Ed")]
	[DataRow("http://example.com/a|b^c`d{e}", "/a%7Cb%5Ec%60d%7Be%7D")]
	[DataRow("http://example.com/a[b]c", "/a%5Bb%5Dc")]
	[DataRow("http://example.com/a?x[0]=1&y]=[", "/a?x%5B0%5D=1&y%5D=%5B")]
	[DataRow("http://example.com/-._~!$&'()*+,;=:@/?%", "/-._~!$&'()*+,;=:@/?%")]
	[DataRow("http://example.com/a\U0001002Fb", "/a%F0%90%80%AFb")]
	[DataRow("http://example.com/a\U0001003Fb", "/a%F0%90%80%BFb")]
	[DataRow("http://example.com/a\U00010041b", "/a%F0%90%81%81b")]
	[DataRow("http://example.com/../a/./b", "/../a/./b")]
	public void A_character_that_the_grammar_does_not_allow_is_percent_encoded_and_nothing_else_is_changed(string text, string pathAndQuery)
	{
		Assert.AreEqual(pathAndQuery, Parse(text).PathAndQuery);
	}

	[TestMethod]
	public void A_lone_surrogate_is_not_text_and_so_is_not_encoded()
	{
		Assert.AreEqual("The path or the query of the address is not valid text.", Problem("http://example.com/\ud800"));
		Assert.AreEqual("The path or the query of the address is not valid text.", Problem("http://example.com/a?\udc00b"));
	}

	[TestMethod]
	public void The_fragment_is_never_part_of_what_is_requested()
	{
		Assert.AreEqual("/a", Parse("http://example.com/a#x?y").PathAndQuery);
		Assert.AreEqual("/", Parse("http://example.com#x/y").PathAndQuery);
		Assert.AreEqual("/?a=1", Parse("http://example.com?a=1#b").PathAndQuery);
	}

	// ---- what is refused ----------------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	[DataRow(null)]
	[DataRow("")]
	[DataRow("   ")]
	public void An_empty_address_is_refused(string? text)
	{
		Assert.AreEqual("The address is empty.", Problem(text));
	}

	[TestMethod]
	[DataRow("example.com")]
	[DataRow("//example.com/")]
	[DataRow("ftp://example.com/")]
	[DataRow("file:///etc/passwd")]
	[DataRow("httpx://example.com/")]
	[DataRow("http:example.com")]
	[DataRow("https:/example.com")]
	[DataRow("ws://example.com/")]
	[DataRow("javascript:alert(1)")]
	public void An_address_must_start_with_http_or_https(string text)
	{
		Assert.AreEqual("The address must start with http:// or https://.", Problem(text));
	}

	[TestMethod]
	[DataRow("http://user@example.com/")]
	[DataRow("http://user:secret@example.com/")]
	[DataRow("https://:secret@example.com/")]
	[DataRow("http://example.com@evil.example/")]
	[DataRow("http://example.com:80@evil.example/")]
	public void User_information_in_an_address_is_refused_so_that_a_credential_is_not_kept_in_a_history_or_a_log(string text)
	{
		Assert.AreEqual("An address with a user name or a password is not accepted: give the credentials in a header.", Problem(text));
	}

	[TestMethod]
	public void An_at_sign_after_the_authority_is_part_of_the_path_and_not_user_information()
	{
		HttpUrl url = Parse("http://example.com/@user");

		Assert.AreEqual("example.com", url.Target.Host);
		Assert.AreEqual("/@user", url.PathAndQuery);
		Assert.AreEqual("/?a=@b", Parse("http://example.com?a=@b").PathAndQuery);
	}

	[TestMethod]
	[DataRow("http://")]
	[DataRow("http:///path")]
	[DataRow("http://:80/")]
	[DataRow("http://example.com:0/")]
	[DataRow("http://example.com:65536/")]
	[DataRow("http://example.com:/")]
	[DataRow("http://example.com:8o/")]
	[DataRow("http://exa mple.com/")]
	[DataRow("http://-example.com/")]
	[DataRow("http://example..com/")]
	[DataRow("http://127.1/")]
	[DataRow("http://2130706433/")]
	[DataRow("http://0x7f.0.0.1/")]
	[DataRow("http://[::1/")]
	[DataRow("http://[fe80::1%25en0]/")]
	[DataRow("http://[fe80::1%en0]/")]
	[DataRow("http://::1/")]
	[DataRow("http://#frag")]
	[DataRow("https://#/path")]
	[DataRow("http://#@example.com/")]
	public void A_host_or_port_that_NetworkTarget_does_not_accept_is_refused(string text)
	{
		Assert.AreEqual("The host or the port of the address is not valid (a name, or an address written in full, and a port from 1 to 65535).", Problem(text));
	}

	[TestMethod]
	[DataRow("http://example.com/a\nb")]
	[DataRow("http://example.com/a\rb")]
	[DataRow("http://example.com/a\tb")]
	[DataRow("http://example.com/a\0b")]
	[DataRow("http://example.com/a\u007fb")]
	[DataRow("http://example.com/a\\b")]
	[DataRow("http://example.com\\@evil.example/")]
	[DataRow("http://example.com/\u001b[2J")]
	public void A_control_character_or_a_backslash_is_refused_wherever_it_is(string text)
	{
		Assert.AreEqual("The address has a control character or a backslash in it.", Problem(text));
	}

	[TestMethod]
	public void An_address_is_at_most_8192_characters_long()
	{
		string atLimit = "http://example.com/" + new string('a', HttpUrl.MaxLength - "http://example.com/".Length);
		string over = atLimit + "a";

		Assert.AreEqual(HttpUrl.MaxLength, atLimit.Length);
		Assert.AreEqual(atLimit, Parse(atLimit).Text);
		Assert.AreEqual("The address is longer than 8192 characters.", Problem(over));
	}

	[TestMethod]
	public void What_is_written_for_the_wire_is_limited_as_well_as_what_was_typed()
	{
		HttpUrl fits = Parse("http://example.com/" + new string('\u00fc', 1000));

		Assert.AreEqual("/" + string.Concat(Enumerable.Repeat("%C3%BC", 1000)), fits.PathAndQuery);

		// Each of these characters is two bytes, so six characters once encoded: 1365 of them and the slash are 8191 characters, 1366 are 8197.
		Assert.AreEqual(8191, Parse("http://example.com/" + new string('\u00fc', 1365)).PathAndQuery.Length);
		Assert.AreEqual(8192, Parse("http://example.com/" + new string('\u00fc', 1365) + "a").PathAndQuery.Length);
		Assert.AreEqual("The path and the query are longer than 8192 characters once their special characters are encoded.", Problem("http://example.com/" + new string('\u00fc', 1365) + "aa"));
		Assert.AreEqual("The path and the query are longer than 8192 characters once their special characters are encoded.", Problem("http://example.com/" + new string('\u00fc', 1366)));
	}

	// ---- the same origin ----------------------------------------------------------------------------------------------------------------------------------------

	[TestMethod]
	[DataRow("http://example.com/a", "http://example.com/b", true)]
	[DataRow("http://example.com/a", "http://example.com:80/b", true)]
	[DataRow("http://example.com/a", "http://EXAMPLE.com./b", true)]
	[DataRow("https://example.com/a", "https://example.com:443/b?x", true)]
	[DataRow("http://example.com/a", "https://example.com/a", false)]
	[DataRow("http://example.com:443/a", "https://example.com/a", false)]
	[DataRow("https://example.com:80/a", "http://example.com/a", false)]
	[DataRow("http://example.com/a", "http://example.com:8080/a", false)]
	[DataRow("http://example.com/a", "http://www.example.com/a", false)]
	[DataRow("http://example.com/a", "http://example.org/a", false)]
	[DataRow("http://127.0.0.1/a", "http://localhost/a", false)]
	[DataRow("https://example.com:443/a", "https://example.com:444/a", false)]
	public void An_origin_is_the_scheme_the_host_and_the_port(string one, string other, bool same)
	{
		Assert.AreEqual(same, Parse(one).SameOrigin(Parse(other)));
		Assert.AreEqual(same, Parse(other).SameOrigin(Parse(one)));
	}

	// ---- resolving the Location of a redirect -------------------------------------------------------------------------------------------------------------------

	private static HttpUrl Resolve(string baseUrl, string? location)
	{
		HttpLocationProblem problem = Parse(baseUrl).TryResolve(location, out HttpUrl? next);

		Assert.AreEqual(HttpLocationProblem.None, problem, $"{baseUrl} + {location}");
		Assert.IsNotNull(next);

		return next;
	}

	private static HttpLocationProblem ResolveProblem(string baseUrl, string? location)
	{
		HttpLocationProblem problem = Parse(baseUrl).TryResolve(location, out HttpUrl? next);

		Assert.IsNull(next, $"{baseUrl} + {location} was accepted as {next?.Text}");

		return problem;
	}

	[TestMethod]
	[DataRow("https://example.com/a/b?x=1", "/c", "https://example.com/c")]
	[DataRow("https://example.com/a/b?x=1", "c", "https://example.com/a/c")]
	[DataRow("https://example.com/a/b?x=1", "./c?y=2", "https://example.com/a/c?y=2")]
	[DataRow("https://example.com/a/b?x=1", "../c", "https://example.com/c")]
	[DataRow("https://example.com/a/b/c", "../../d", "https://example.com/d")]
	[DataRow("https://example.com/a/b?x=1", "../../../../c", "https://example.com/c")]
	[DataRow("https://example.com/a/b?x=1", "?y=2", "https://example.com/a/b?y=2")]
	[DataRow("https://example.com/a/b?x=1", "#top", "https://example.com/a/b?x=1")]
	[DataRow("https://example.com/a/b?x=1", "", null)]
	[DataRow("https://example.com/a/b?x=1", "/c#frag", "https://example.com/c")]
	[DataRow("https://example.com/a/b", "c d", "https://example.com/a/c%20d")]
	[DataRow("https://example.com/a/b", "\u00fc", "https://example.com/a/%C3%BC")]
	[DataRow("https://example.com:8443/a/b", "/c", "https://example.com:8443/c")]
	[DataRow("http://example.com/a/b", "/c", "http://example.com/c")]
	[DataRow("https://example.com/a/b", "//other.example/p", "https://other.example/p")]
	[DataRow("http://example.com/a/b", "//other.example:81/p?q", "http://other.example:81/p?q")]
	[DataRow("https://example.com/a/b", "http://other.example/p", "http://other.example/p")]
	[DataRow("http://example.com/a/b", "HTTPS://Other.Example:444/p", "https://other.example:444/p")]
	[DataRow("https://example.com/a/b", "  /c  ", "https://example.com/c")]
	[DataRow("https://example.com/a/b", "  //other.example/p  ", "https://other.example/p")]
	[DataRow("https://example.com/a/b", " http://other.example/p ", "http://other.example/p")]
	[DataRow("https://example.com/a/b", "ab_:c", "https://example.com/a/ab_:c")]
	[DataRow("https://example.com/a/b", "1a:b", "https://example.com/a/1a:b")]
	[DataRow("https://[::1]:8443/a/b", "/c", "https://[::1]:8443/c")]
	public void A_location_is_resolved_against_the_address_that_was_requested_as_a_browser_does(string baseUrl, string location, string? expected)
	{
		if (expected is null)
		{
			Assert.AreEqual(HttpLocationProblem.Invalid, ResolveProblem(baseUrl, location));

			return;
		}

		Assert.AreEqual(expected, Resolve(baseUrl, location).Text);
	}

	[TestMethod]
	public void A_missing_location_is_invalid()
	{
		Assert.AreEqual(HttpLocationProblem.Invalid, ResolveProblem("http://example.com/", null));
		Assert.AreEqual(HttpLocationProblem.Invalid, ResolveProblem("http://example.com/", "   "));
	}

	[TestMethod]
	[DataRow("ftp://example.com/")]
	[DataRow("file:///etc/passwd")]
	[DataRow("javascript:alert(1)")]
	[DataRow("mailto:a@example.com")]
	[DataRow("data:text/plain,x")]
	[DataRow("gopher://example.com/")]
	[DataRow("ws://example.com/")]
	[DataRow("x-y.z+1:rest")]
	[DataRow("FTP://EXAMPLE.COM/")]
	[DataRow("a:b")]
	[DataRow("x:80")]
	[DataRow("ab:c")]
	public void A_location_with_another_scheme_is_a_problem_of_its_own(string location)
	{
		Assert.AreEqual(HttpLocationProblem.Scheme, ResolveProblem("https://example.com/a", location));
	}

	[TestMethod]
	[DataRow("http:evil.example")]
	[DataRow("https:/evil.example")]
	[DataRow("http://user@evil.example/")]
	[DataRow("http://user:pw@evil.example/")]
	[DataRow("http://evil.example\\@good.example/")]
	[DataRow("/\\evil.example/")]
	[DataRow("\\\\evil.example/")]
	[DataRow("///evil.example/")]
	[DataRow("////evil.example/")]
	[DataRow("//")]
	[DataRow("//:80/")]
	[DataRow("//user@evil.example/")]
	[DataRow("/a\nb")]
	[DataRow("/a\r\nSet-Cookie: x=y")]
	[DataRow("/a\0b")]
	[DataRow("//evil.example\\@good.example/")]
	[DataRow("a|b")]
	[DataRow("C|windows")]
	[DataRow("http://127.1/")]
	[DataRow("http://example.com:99999/")]
	public void A_location_that_would_mean_another_host_than_it_says_or_is_not_an_address_is_invalid(string location)
	{
		Assert.AreEqual(HttpLocationProblem.Invalid, ResolveProblem("https://example.com/a", location));
	}

	[TestMethod]
	public void A_relative_location_never_changes_the_host_that_it_is_resolved_against()
	{
		string[] locations = ["/a", "b", "../c", "?q", "/%2f%2fevil.example/", "%2f%2fevil.example", "/.%2e/x", ".//evil.example/", "/..;/x", "x@evil.example", "/x@evil.example", ":80", "a:80"];

		foreach (string location in locations)
		{
			HttpLocationProblem problem = Parse("https://example.com/dir/page").TryResolve(location, out HttpUrl? next);

			if (problem is not HttpLocationProblem.None)
				continue;

			Assert.IsNotNull(next);
			Assert.AreEqual("example.com", next.Target.Host, location);
			Assert.AreEqual(443, next.Target.Port, location);
			Assert.IsTrue(next.IsHttps, location);
		}
	}

	[TestMethod]
	public void A_location_that_is_resolved_is_written_in_the_one_form_that_is_requested()
	{
		HttpUrl next = Resolve("https://example.com/a", "HTTPS://EXAMPLE.com:443/Path?Q=%7e");

		Assert.AreEqual("https://example.com/Path?Q=%7e", next.Text);
		Assert.AreEqual(Parse("https://example.com/Path?Q=%7e"), next);
	}
}
