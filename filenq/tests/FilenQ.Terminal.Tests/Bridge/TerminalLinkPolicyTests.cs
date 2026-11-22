// Copyright (c) FilenQ Workspace. Licensing status of FilenQ-authored files: see docs/LICENSING.md.

using FilenQ.Terminal.Bridge;

namespace FilenQ.Terminal.Tests.Bridge;

/// <summary>
/// Text in a terminal is whatever the program printed, so a link in it can name anything: a file, a script, a handler of the system. Only an address of
/// the web gets as far as a question to the person, and it is shown the way that it will be opened.
/// </summary>
[TestClass]
public sealed class TerminalLinkPolicyTests
{
	private static Uri Accept(string text)
	{
		Assert.IsTrue(TerminalLinkPolicy.TryAccept(text, out Uri? link), $"was refused: {text}");
		Assert.IsNotNull(link);

		return link;
	}

	private static void Refuse(string text)
	{
		Assert.IsFalse(TerminalLinkPolicy.TryAccept(text, out Uri? link), $"was accepted: {text}");
		Assert.IsNull(link);
	}

	[TestMethod]
	[DataRow("http://example.org/", "http://example.org/")]
	[DataRow("https://example.org/", "https://example.org/")]
	[DataRow("https://example.org", "https://example.org/")]
	[DataRow("https://example.org:8443/a/b?c=d&e=f#g", "https://example.org:8443/a/b?c=d&e=f#g")]
	[DataRow("HTTPS://EXAMPLE.ORG/Path", "https://example.org/Path")]
	[DataRow("http://192.0.2.7:8080/status", "http://192.0.2.7:8080/status")]
	[DataRow("https://[2001:db8::1]/x", "https://[2001:db8::1]/x")]
	[DataRow("https://example.org/a%20b", "https://example.org/a%20b")]
	[DataRow("http://localhost/", "http://localhost/")]
	[DataRow("https://example.org/user@host?mail=a@b.example#@x", "https://example.org/user@host?mail=a@b.example#@x")]
	[DataRow("https://example.org?mail=a@b.example", "https://example.org/?mail=a@b.example")]
	[DataRow("https://example.org#@x", "https://example.org/#@x")]
	public void A_web_address_is_offered_in_the_form_that_will_be_opened(string text, string shown)
		=> Assert.AreEqual(shown, Accept(text).AbsoluteUri);

	[TestMethod]
	[DataRow("https://b\u00fccher.example/", "https://xn--bcher-kva.example/")]
	[DataRow("https://B\u00dcCHER.example/", "https://xn--bcher-kva.example/")]
	[DataRow("https://m\u00fcnchen.de:8443/a/b?c=d#e", "https://xn--mnchen-3ya.de:8443/a/b?c=d#e")]
	[DataRow("https://\u65e5\u672c\u8a9e.jp/", "https://xn--wgv71a119e.jp/")]
	[DataRow("http://\u0430pple.com/login", "http://xn--pple-43d.com/login")]
	[DataRow("https://ex\u0430mple.org/", "https://xn--exmple-4nf.org/")]
	[DataRow("https://xn--bcher-kva.example/", "https://xn--bcher-kva.example/")]
	public void A_host_name_of_other_letters_is_shown_the_way_that_the_network_will_see_it(string text, string shown)
	{
		// What a person is shown must be what is opened: the letters that look alike in two scripts are different names, and only the encoded form tells.
		Uri link = Accept(text);

		Assert.AreEqual(shown, link.AbsoluteUri);
	}

	[TestMethod]
	[DataRow("https://\u0430pple.com/")]
	[DataRow("https://b\u00fccher.example:8443/x")]
	public void What_is_shown_and_what_is_opened_is_the_same_address_in_the_letters_of_the_network(string text)
	{
		Uri link = Accept(text);

		Assert.IsTrue(link.AbsoluteUri.All(char.IsAscii), $"not ASCII: {link.AbsoluteUri}");
		Assert.AreEqual(link.AbsoluteUri, link.ToString());
	}

	[TestMethod]
	[DataRow("javascript:alert(1)")]
	[DataRow("JavaScript:alert(1)")]
	[DataRow("file:///etc/passwd")]
	[DataRow("file://server/share/x.exe")]
	[DataRow("ftp://example.org/x")]
	[DataRow("ssh://example.org/")]
	[DataRow("mailto:x@example.org")]
	[DataRow("tel:+420123456789")]
	[DataRow("ms-settings:network")]
	[DataRow("ms-msdt:/id PCWDiagnostic")]
	[DataRow("search-ms:query=x")]
	[DataRow("data:text/html,<script>alert(1)</script>")]
	[DataRow("vbscript:msgbox(1)")]
	[DataRow("steam://run/1")]
	[DataRow("x-man-page://ls")]
	[DataRow("\\\\server\\share\\x.exe")]
	[DataRow("C:\\Windows\\System32\\calc.exe")]
	public void An_address_that_is_not_http_or_https_is_not_offered(string text)
		=> Refuse(text);

	[TestMethod]
	[DataRow("")]
	[DataRow("example.org")]
	[DataRow("www.example.org/path")]
	[DataRow("//example.org/x")]
	[DataRow("/etc/passwd")]
	[DataRow("../x")]
	[DataRow("http://")]
	[DataRow("https:///path")]
	[DataRow("http://:80/")]
	[DataRow("http://example.org:99999/")]
	[DataRow("http://example.org:abc/")]
	[DataRow("http://exa_mple.org:-1/")]
	public void Something_that_is_not_an_absolute_address_with_a_host_is_not_offered(string text)
		=> Refuse(text);

	[TestMethod]
	[DataRow("http://user@example.org/")]
	[DataRow("http://user:password@example.org/")]
	[DataRow("https://bank.example@evil.example/")]
	[DataRow("https://bank.example:443@evil.example/")]
	[DataRow("https://bank.example%2f@evil.example/")]
	[DataRow("https://:@example.org/")]
	[DataRow("https://@example.org/")]
	[DataRow("https://@@example.org/")]
	[DataRow("http://@192.0.2.7/")]
	public void An_address_with_a_user_name_or_password_before_the_host_is_not_offered_because_it_reads_like_one_site_and_goes_to_another(string text)
		=> Refuse(text);

	[TestMethod]
	[DataRow("https://example.org/a b")]
	[DataRow("https://exa mple.org/")]
	[DataRow(" https://example.org/")]
	[DataRow("https://example.org/ ")]
	[DataRow("https://example.org/\tx")]
	[DataRow("https://example.org/\nx")]
	[DataRow("https://example.org/\rx")]
	[DataRow("https://example.org/\u0000x")]
	[DataRow("https://example.org/\u001bx")]
	[DataRow("https://example.org/\u007fx")]
	[DataRow("https://example.org/\u0085x")]
	[DataRow("https://example.org/\u00a0x")]
	[DataRow("https://example.org/\u2028x")]
	[DataRow("https://example.org/\u3000x")]
	[DataRow("https://example.org/\u202ex")]
	[DataRow("https://example.org/\u2066x")]
	[DataRow("https://example.org/\u200fx")]
	public void Anything_in_the_address_that_hides_or_breaks_it_is_a_reason_not_to_offer_it(string text)
		=> Refuse(text);

	[TestMethod]
	public void An_address_of_exactly_the_longest_length_is_offered_and_one_more_character_is_not()
	{
		string prefix = "https://example.org/";

		_ = Accept(prefix + new string('p', BridgeLimits.MaxLinkChars - prefix.Length));

		Refuse(prefix + new string('p', BridgeLimits.MaxLinkChars - prefix.Length + 1));
	}

	[TestMethod]
	public void Null_is_a_programming_error()
		=> Assert.ThrowsExactly<ArgumentNullException>(() => TerminalLinkPolicy.TryAccept(null!, out _));
}
